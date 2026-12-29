// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI
import UniformTypeIdentifiers

struct AssistantSettings:View {
    @EnvironmentObject private var store:WorkbenchStore
    @ObservedObject var agent:DesktopAssistant
    @State private var draft=AssistantOptions()
    @State private var secret=""
    @State private var models:[String]=[]
    @State private var tab=0
    @State private var testing=false
    @State private var notice:String?
    @State private var forgetting=false
    private var changed:Bool {draft != (store.settings.assistant ?? AssistantOptions()) || !secret.isEmpty}
    var body:some View {
        VStack(alignment:.leading,spacing:15) {
            HStack {
                Image(systemName:"sparkles").font(.system(size:29)).frame(width:52,height:52)
                    .background(.primary.opacity(0.1),in:Circle())
                VStack(alignment:.leading,spacing:4) {
                    Text("LivingAgent").font(.system(size:20,weight:.semibold))
                    Text("配置后可在启动页对话，也能从崩溃报告带入诊断摘要。").font(.callout).opacity(0.85)
                }
                Spacer()
                Toggle("启用 LivingAgent",isOn:$draft.enabled).labelsHidden().toggleStyle(GlassSwitch())
            }.padding(18).frosted(radius:15)
            WorkbenchSegments(title:"助手设置",selection:$tab,entries:[(0,"模型"),(1,"对话"),(2,"工具")])
            switch tab {
            case 0:connection
            case 1:conversation
            default:tools
            }
            if let notice {Text(notice).textSelection(.enabled).padding(10).frosted()}
            HStack {
                Action(title:"保存设置",prominent:true){save()}.disabled(!changed || !draft.valid || draft.model.isEmpty || store.preview)
                Action(title:"打开对话",symbol:"bubble.left.and.bubble.right"){
                    agent.open=true;store.nav.visit(.home)
                }.disabled(changed || !draft.enabled)
                if changed {Text("有未保存的修改").font(.caption)}
            }
        }
        .onAppear{draft=store.settings.assistant ?? AssistantOptions()}
        .onChange(of:draft.identity){_ in secret="";models=[];notice=nil}
        .onDisappear{secret=""}
        .alert("移除当前地址的模型密钥？",isPresented:$forgetting) {
            Button("取消",role:.cancel){}
            Button("移除",role:.destructive) {
                do {try AssistantKey.store("",for:draft);secret="";notice="已从钥匙串移除。"}
                catch {notice=error.localizedDescription}
            }
        }
    }
    @ViewBuilder private var connection:some View {
        SettingsGroup(title:"模型服务") {
            SettingsRow(title:"接口类型") {
                GlassChoice(title:"协议",selection:$draft.provider,values:["openai","anthropic"],
                    name:{$0=="anthropic" ? "Anthropic Messages":"OpenAI 兼容"})
                .onChange(of:draft.provider) {kind in
                    draft.endpoint=kind=="openai" ? "https://api.deepseek.com/v1":"https://api.anthropic.com"
                    draft.model=kind=="openai" ? "deepseek-chat":""
                }
            }
            Divider()
            VStack(alignment:.leading,spacing:9) {
                Text("服务地址").fontWeight(.medium)
                TextField("HTTPS Base URL 或本地回环地址",text:$draft.endpoint).glassInput()
                Text("模型密钥").fontWeight(.medium)
                SecureField("留空使用此地址已保存的密钥",text:$secret).glassInput()
                Text("密钥只保存在本机钥匙串，并按接口地址单独管理。切换接口时请重新填写。")
                    .font(.callout).opacity(0.85)
                HStack {
                    Action(title:testing ? "获取中…":"获取模型",symbol:"arrow.clockwise"){discover()}
                        .disabled(testing || !draft.valid || store.preview)
                    Action(title:"移除密钥",tone:.danger){forgetting=true}.disabled(store.preview || !draft.valid)
                }
                Text("模型 ID").fontWeight(.medium)
                TextField("填写模型名称",text:$draft.model).glassInput()
                if !models.isEmpty {DownloadChoice(label:"已发现的模型",value:$draft.model,options:models)}
            }.padding(.vertical,12)
        }
    }
    private var conversation:some View {
        SettingsGroup(title:"对话选项") {
            SettingsRow(title:"推理强度",note:"部分模型只支持自动档。") {
                GlassChoice(title:"推理强度",selection:$draft.effort,values:["Auto","Low","Medium","High","ExtraHigh","Max"],name:{$0})
            }
            Divider()
            SettingsRow(title:"最大输出长度") {
                Stepper("\(draft.maxTokens) tokens",value:$draft.maxTokens,in:512...16384,step:512)
            }
            Divider()
            SettingsRow(title:"记录对话历史",note:"保存在本机，最多 60 个会话。关闭后不再保存新消息。") {
                Toggle("记录历史",isOn:$draft.remember).toggleStyle(GlassSwitch()).labelsHidden()
            }
        }
    }
    private var tools:some View {
        SettingsGroup(title:"工具权限") {
            SettingsRow(title:"允许建议更改设置",note:"支持界面、日志、模组检查、游戏窗口和自动检查更新。每次修改都需在本机核对并确认，可撤销。") {
                Toggle("设置建议",isOn:$draft.suggestions).toggleStyle(GlassSwitch()).labelsHidden()
            }
            Divider()
            Text("聊天不自动读取文件、钥匙串凭据或诊断报告。发送前请核对内容。诊断对话不会调用设置工具。")
                .font(.callout).fixedSize(horizontal:false,vertical:true).padding(.vertical,14)
        }
    }
    private func save() {
        do {
            guard draft.valid else {throw WorkbenchError("请检查接口地址。")}
            if !secret.isEmpty {try AssistantKey.store(secret,for:draft)}
            store.settings.assistant=draft
            if !draft.enabled {agent.stop();agent.open=false}
            secret="";notice="LivingAgent 设置已保存。"
        } catch {notice=error.localizedDescription}
    }
    private func discover() {
        struct Models:Decodable {let models:[String]}
        guard !testing else {return}
        let options=draft
        let credential=secret
        testing=true
        Task {
            defer {testing=false}
            do {
                let key=try credential.isEmpty ? AssistantKey.read(options):credential
                let result:Models=try await Core.call(.agent,options.request("models",key:key))
                guard draft.identity==options.identity else {return}
                models=Array(Set(result.models)).sorted()
                notice="在 \(options.host) 找到 \(models.count) 个模型。"
            } catch {notice=error.localizedDescription}
        }
    }
}

struct HomeWorkspace:View {
    @ObservedObject var agent:DesktopAssistant
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @State private var review:AssistantReview?
    var body:some View {
        if let config=store.settings.assistant,config.enabled {
            VStack(spacing:12) {
                HStack(spacing:5) {
                    WorkbenchSegments(title:"启动页",selection:$agent.open,entries:[(false,"主页"),(true,"LivingAgent")])
                        .frame(width:202).frosted()
                    Spacer()
                    if agent.open {
                        if let last=agent.undo.last {
                            IconAction(symbol:"arrow.uturn.backward",help:"撤销上次修改") {
                                do {review=try last.reverse(current:store.settings)}
                                catch {store.failure=Message(text:error.localizedDescription)}
                            }
                        }
                        IconAction(symbol:"plus.bubble",help:"新建对话"){agent.newThread()}.disabled(agent.running)
                        IconAction(symbol:"clock.arrow.circlepath",help:"聊天记录",active:agent.showHistory){
                            withAnimation(style.spring){agent.showHistory.toggle()}
                        }
                        IconAction(symbol:"gearshape",help:"LivingAgent 设置"){store.nav.push(.tools(.assistant))}
                    }
                }.padding(.trailing,146)
                if agent.open {
                    ChatView(agent:agent,options:config,review:$review).padding(.trailing,25).padding(.bottom,24)
                        .transition(style.motion ? WorkbenchMotion.swap(direction:1):.identity)
                } else {HomeContent()}
            }
            .padding(.top,16)
            .animation(style.motion ? WorkbenchMotion.page:nil,value:agent.open)
            .alert(item:$review){batch in
                Alert(title:Text(batch.undo ? "撤销这组修改？":"应用这组设置？"),message:Text(batch.lines),
                    primaryButton:.default(Text(batch.undo ? "撤销":"应用")){
                        do {
                            guard !store.locked else {throw WorkbenchError("请等待当前任务结束后再修改设置。")}
                            store.settings=try agent.apply(batch,current:store.settings)
                            store.show(batch.undo ? "已撤销":"已应用设置")
                        } catch {store.failure=Message(text:error.localizedDescription)}
                    },secondaryButton:.cancel(Text("取消")))
            }
        } else {HomeContent()}
    }
}

private struct ChatView:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @ObservedObject var agent:DesktopAssistant
    let options:AssistantOptions
    @Binding var review:AssistantReview?
    @State private var remove:AgentThread?
    @State private var search=""
    @State private var confirm=false
    @FocusState private var focus:Bool
    var body:some View {
        VStack(spacing:12) {
            HStack {
                Image(systemName:agent.current.diagnosis || agent.draftDiagnosis ? "stethoscope":"sparkles")
                Text(agent.draftDiagnosis ? "崩溃诊断":agent.current.title).fontWeight(.semibold).lineLimit(1)
                Spacer()
                Text(options.model).font(.callout).lineLimit(1).opacity(0.85)
            }.padding(12).frosted()
            if agent.showHistory {
                history
            } else {
                ScrollViewReader {proxy in
                    ScrollView {
                        LazyVStack(alignment:.leading,spacing:12) {
                            if agent.current.messages.isEmpty {
                                intro
                            }
                            ForEach(agent.current.messages) {message in bubble(message)}
                            if agent.running {
                                if agent.live.isEmpty {ProgressView("正在生成…").padding(14).frosted()}
                                else {bubble(AgentMessage("assistant",agent.live))}
                            }
                            if let issue=agent.problem {Text(issue).textSelection(.enabled).padding(10).frosted()}
                            Color.clear.frame(height:1).id("end")
                        }.padding(.bottom,6)
                    }.onChange(of:agent.live){_ in proxy.scrollTo("end",anchor:.bottom)}
                        .onChange(of:agent.current.messages.count){_ in proxy.scrollTo("end",anchor:.bottom)}
                }
                composer
            }
        }.onAppear {if !store.preview {agent.restoreHistory()}}
        .alert(item:$remove){item in
            Alert(title:Text("删除本地对话？"),message:Text(item.title),
                  primaryButton:.destructive(Text("删除")){agent.remove(item.id)},
                  secondaryButton:.cancel(Text("取消")))
        }
        .alert("把诊断摘要发给 \(options.host)？",isPresented:$confirm) {
            Button("取消",role:.cancel){}
            Button("发送"){agent.send(options)}
        } message:{Text("只会发送当前对话及输入框中的内容。请先移除隐私信息。")}
    }
    private var intro:some View {
        VStack(alignment:.leading,spacing:16) {
            HStack {
                Image(systemName:"sparkles").font(.system(size:30))
                Text("有什么可以帮你？").font(.system(size:22,weight:.semibold))
            }
            Text("提问前请检查当前模型和接口。不要在消息中粘贴账号、密钥或登录代码。").font(.callout).opacity(0.9)
            if !agent.draftDiagnosis {
                ForEach(["分析游戏启动失败的原因","选择合适的 Java 版本","如何解决模组冲突？"],id:\.self){text in
                    Button {agent.pendingText=text;focus=true} label:{
                        HStack {Text(text);Spacer();Image(systemName:"arrow.up.left")}
                            .padding(10).background(style.selection,in:RoundedRectangle(cornerRadius:9))
                    }.buttonStyle(Feedback())
                }
            }
        }.frame(maxWidth:.infinity,alignment:.leading).padding(20).frosted(radius:16)
    }
    private var history:some View {
        VStack {
            LocalSearch(query:$search,prompt:"搜索历史对话"){agent.restoreHistory()}
            let entries=agent.saved.filter {search.isEmpty || $0.title.localizedCaseInsensitiveContains(search)}
            if entries.isEmpty {Text("暂无符合条件的对话").padding()}
            ScrollView {
                LazyVStack(spacing:5) {
                    ForEach(entries){item in
                        HStack {
                            Button {agent.newThread(item)} label:{
                                VStack(alignment:.leading) {
                                    Text(item.title).fontWeight(.semibold).lineLimit(1)
                                    Text(item.changed.formatted()).font(.caption)
                                }.frame(maxWidth:.infinity,alignment:.leading).contentShape(Rectangle())
                            }.buttonStyle(Feedback())
                            IconAction(symbol:"trash",help:"删除对话"){remove=item}
                        }.padding(9).background(style.selection,in:RoundedRectangle(cornerRadius:8))
                    }
                }.disabled(agent.running)
            }
        }.padding(12).frosted(radius:14)
    }
    private func bubble(_ message:AgentMessage)->some View {
        let user=message.role=="user"
        return HStack(alignment:.top,spacing:12) {
            if user {Spacer(minLength:34)}
            else {Image(systemName:"sparkles").frame(width:26,height:26).frosted()}
            VStack(alignment:.leading,spacing:8) {
                Text(verbatim:message.text).textSelection(.enabled).fixedSize(horizontal:false,vertical:true)
                if !message.changes.isEmpty {
                    Divider()
                    ForEach(message.changes){change in
                        HStack {Text(change.label);Spacer();Text(change.display).fontWeight(.medium)}
                    }
                    Action(title:"审阅设置",symbol:"checklist",prominent:true) {
                        do {review=try AssistantReview(current:store.settings,changes:message.changes)}
                        catch {store.failure=Message(text:error.localizedDescription)}
                    }.disabled(store.locked)
                }
                Button("复制"){copyText(message.text)}.buttonStyle(Feedback()).font(.caption).opacity(0.82)
            }.padding(13).frosted(radius:14)
            if !user {Spacer(minLength:28)}
        }
    }
    private var composer:some View {
        VStack(alignment:.leading,spacing:6) {
            TextEditor(text:$agent.pendingText).font(.system(size:14)).focused($focus)
                .scrollContentBackground(.hidden).frame(height:72)
                .overlay(alignment:.topLeading){
                    if agent.pendingText.isEmpty {Text("输入问题，按 ⌘Return 发送").opacity(0.52).padding(.leading,5).allowsHitTesting(false)}
                }
            HStack {
                IconAction(symbol:"paperclip",help:"将本地纯文本插入草稿"){attach()}.disabled(agent.running || store.preview)
                Text(options.host).font(.caption).opacity(0.78).lineLimit(1)
                Spacer()
                if agent.running {Action(title:"停止",symbol:"stop.fill"){agent.stop()}}
                else {
                    Action(title:"发送",symbol:"arrow.up",prominent:true) {
                        if agent.draftDiagnosis {confirm=true} else {agent.send(options)}
                    }.keyboardShortcut(.return,modifiers:.command)
                        .disabled(store.preview || agent.pendingText.trimmingCharacters(in:.whitespacesAndNewlines).isEmpty)
                }
            }
        }.padding(12).frosted(radius:15)
    }
    private func attach() {
        let panel=NSOpenPanel()
        panel.allowedContentTypes=[.text,.plainText,.json]
        guard panel.runModal() == .OK,let url=panel.url else {return}
        do {
            let info=try url.resourceValues(forKeys:[.isRegularFileKey,.isSymbolicLinkKey,.fileSizeKey])
            guard info.isRegularFile==true, info.isSymbolicLink != true, (info.fileSize ?? 0)<=24000 else {
                throw WorkbenchError("请选择不超过 24 KB 的普通文本文件。")
            }
            let text=try String(contentsOf:url,encoding:.utf8)
            guard text.utf8.count+agent.pendingText.utf8.count<31000 else {throw WorkbenchError("草稿过长，请先缩短文本。")}
            agent.pendingText+="\n"+url.lastPathComponent+"\n"+text
            focus=true
        } catch {store.failure=Message(text:error.localizedDescription)}
    }
}
