// SPDX-License-Identifier: MPL-2.0
import AppKit
import Security
import SwiftUI

struct AssistantOptions:Codable,Equatable {
    var enabled=false
    var provider="openai"
    var endpoint="https://api.deepseek.com/v1"
    var model="deepseek-chat"
    var effort="Auto"
    var maxTokens=4096
    var suggestions=false
    var remember=true
    var identity:String {provider+"\n"+endpoint.trimmingCharacters(in:.whitespacesAndNewlines)}
    var sessionKey:String {identity+"\n"+model}
    var host:String {URL(string:endpoint)?.host ?? "未配置接口"}
    var valid:Bool {
        guard let url=URL(string:endpoint),let host=url.host,!host.isEmpty,
              url.user==nil,url.password==nil,url.query==nil,url.fragment==nil,
              endpoint.utf8.count<=1024,!endpoint.contains("\\") else {return false}
        return url.scheme=="https" || (url.scheme=="http" && ["localhost","127.0.0.1","[::1]"].contains(host))
    }
    func request(_ action:String,key:String)throws -> Parameters {
        guard valid else {throw WorkbenchError("请填写 HTTPS 模型接口或本机回环地址。")}
        return ["action":action,"approved":true,"provider":provider,"model":model,"endpoint":endpoint,"key":key,
                "effort":effort,"maxTokens":maxTokens,"settingsEnabled":suggestions]
    }
}

enum AssistantKey {
    #if WORKBENCH_CHECKS
    @MainActor private static var temporary:[String:String]=[:]
    #else
    private static func query(_ identity:String)->[String:Any] {
        [kSecClass as String:kSecClassGenericPassword,
         kSecAttrService as String:"org.pcllf.workbench.macos.living-agent",
         kSecAttrAccount as String:identity]
    }
    #endif
    @MainActor static func read(_ options:AssistantOptions)throws ->String {
        #if WORKBENCH_CHECKS
        return temporary[options.identity] ?? ""
        #else
        var args=query(options.identity)
        args[kSecReturnData as String]=true
        args[kSecMatchLimit as String]=kSecMatchLimitOne
        var value:CFTypeRef?
        let result=SecItemCopyMatching(args as CFDictionary,&value)
        if result==errSecItemNotFound {return ""}
        guard result==errSecSuccess,let bytes=value as? Data,let secret=String(data:bytes,encoding:.utf8) else {
            throw WorkbenchError("无法读取模型密钥，请解锁钥匙串。")
        }
        return secret
        #endif
    }
    @MainActor static func store(_ text:String,for options:AssistantOptions)throws {
        let secret=text.trimmingCharacters(in:.whitespacesAndNewlines)
        guard options.valid,secret.utf8.count<=4096,!secret.contains(where:{$0.isNewline}) else {
            throw WorkbenchError("模型接口或密钥格式有误。")
        }
        #if WORKBENCH_CHECKS
        temporary[options.identity]=secret.isEmpty ? nil:secret
        #else
        var args=query(options.identity)
        let status:OSStatus
        if secret.isEmpty {status=SecItemDelete(args as CFDictionary)}
        else {
            let content=[kSecValueData as String:Data(secret.utf8)]
            var result=SecItemUpdate(args as CFDictionary,content as CFDictionary)
            if result==errSecItemNotFound {
                args[kSecValueData as String]=Data(secret.utf8)
                args[kSecAttrAccessible as String]=kSecAttrAccessibleWhenUnlockedThisDeviceOnly
                result=SecItemAdd(args as CFDictionary,nil)
            }
            status=result
        }
        if status != errSecSuccess && !(status==errSecItemNotFound && secret.isEmpty) {
            throw WorkbenchError("无法更新钥匙串中的模型密钥。")
        }
        #endif
    }
}

struct AssistantChange:Codable,Identifiable,Equatable {
    let key,label:String
    let value:Int
    var id:String {key}
    func applying(to settings:inout Preferences)throws {
        let validBool=(0...1).contains(value)
        switch key {
        case "UiLauncherColorMode" where (0...2).contains(value):settings.theme=[.system,.light,.dark][value]
        case "UiVisualProfile" where (0...2).contains(value):settings.visualPreset=VisualPreset(rawValue:value)
        case "UiSkipWindowAnimations" where validBool:settings.skipWindowMotion=value==1
        case "UiPanelOpacity" where (0...1000).contains(value):settings.transparency=Double(value)/1000
        case "UiBackgroundOpacity" where (0...1000).contains(value):settings.pictureOpacity=Double(value)/1000
        case "UiBackgroundBlur" where (0...100).contains(value):settings.pictureBlur=Double(value)*0.4
        case "LaunchArgumentWindowWidth" where (320...7680).contains(value):settings.width=value
        case "LaunchArgumentWindowHeight" where (240...4320).contains(value):settings.height=value
        case "LaunchArgumentWindowType" where WindowSize.allCases.indices.contains(value):
            settings.gameWindowSize=WindowSize.allCases[value].rawValue
        case "LaunchShowLog" where validBool:settings.openLog=value==1
        case "LaunchModDependencyCheck" where validBool:settings.checkDependencies=value==1
        case "ToolLauncherUpdateAutoCheck" where validBool:
            var config=settings.updates ?? UpdateSettings()
            config.automatic=value==1;settings.updates=config
        default:throw WorkbenchError("这条建议包含不支持的设置或数值，没有应用任何更改。")
        }
    }
    func previous(_ current:Preferences)throws ->AssistantChange {
        let number:Int
        switch key {
        case "UiLauncherColorMode":number=current.theme == .system ? 0:current.theme == .light ? 1:2
        case "UiVisualProfile":number=(current.visualPreset ?? .balanced).rawValue
        case "UiSkipWindowAnimations":number=current.skipWindowMotion==true ? 1:0
        case "UiPanelOpacity":number=Int((current.transparency*1000).rounded())
        case "UiBackgroundOpacity":number=Int(((current.pictureOpacity ?? WallpaperScene.defaultOpacity)*1000).rounded())
        case "UiBackgroundBlur":number=Int(((current.pictureBlur ?? 0)*2.5).rounded())
        case "LaunchArgumentWindowWidth":number=current.width
        case "LaunchArgumentWindowHeight":number=current.height
        case "LaunchArgumentWindowType":number=WindowSize.allCases.firstIndex(of:current.launchSize) ?? 1
        case "LaunchShowLog":number=current.openLog==true ? 1:0
        case "LaunchModDependencyCheck":number=current.checkDependencies==true ? 1:0
        case "ToolLauncherUpdateAutoCheck":number=current.updates?.automatic != false ? 1:0
        default:throw WorkbenchError("未知设置，不能应用。")
        }
        return Self(key:key,label:label,value:number)
    }
    var display:String {
        switch key {
        case "UiLauncherColorMode" where (0...2).contains(value):return ["跟随系统","浅色","深色"][value]
        case "UiVisualProfile":return VisualPreset(rawValue:value)?.title ?? String(value)
        case "UiPanelOpacity","UiBackgroundOpacity":return (Double(value)/1000).formatted(.percent)
        case "UiBackgroundBlur":return "\(value)%"
        case "LaunchArgumentWindowType" where WindowSize.allCases.indices.contains(value):return WindowSize.allCases[value].title
        case "LaunchShowLog","UiSkipWindowAnimations","LaunchModDependencyCheck","ToolLauncherUpdateAutoCheck":return value==1 ? "开启":"关闭"
        default:return String(value)
        }
    }
}

struct AssistantReview:Identifiable {
    let id=UUID()
    let from,to:[AssistantChange]
    let undo:Bool
    init(current:Preferences,changes:[AssistantChange],undo:Bool=false)throws {
        guard changes.count<=20,Set(changes.map(\.id)).count==changes.count,!changes.isEmpty else {
            throw WorkbenchError("设置批次有误。")
        }
        self.undo=undo
        from=try changes.map{try $0.previous(current)}
        to=changes
        _=try result(for:current)
    }
    var lines:String {
        zip(from,to).map {before,after in before.label+"　"+before.display+" → "+after.display}.joined(separator:"\n")
    }
    func result(for current:Preferences)throws ->Preferences {
        guard try from.allSatisfy({try $0.previous(current)==$0}) else {
            throw WorkbenchError("设置已在别处修改，请重新核对。")
        }
        var updated=current
        for item in to {try item.applying(to:&updated)}
        return updated
    }
    func reverse(current:Preferences)throws ->Self {
        guard try to.allSatisfy({try $0.previous(current)==$0}) else {
            throw WorkbenchError("这些选项已被手动修改，不会覆盖后续设置。")
        }
        return try Self(current:current,changes:from,undo:true)
    }
}

struct AgentMessage:Identifiable,Codable,Equatable {
    let id:UUID
    let role,text:String
    let changes:[AssistantChange]
    init(_ role:String,_ text:String,changes:[AssistantChange]=[]) {
        id=UUID();self.role=role;self.text=text;self.changes=changes
    }
}
struct AgentThread:Identifiable,Codable {
    var id=UUID()
    var title="新对话"
    var changed=Date()
    var sessionKey:String
    var diagnosis=false
    var messages:[AgentMessage]=[]
}

struct AgentReply:Decodable {let answer:String;let changes:[AssistantChange]}

@MainActor final class DesktopAssistant:ObservableObject {
    @Published var open=false
    @Published var pendingText=""
    @Published var draftDiagnosis=false
    @Published var showHistory=false
    @Published private(set) var current=AgentThread(sessionKey:"")
    @Published private(set) var saved:[AgentThread]=[]
    @Published private(set) var live=""
    @Published private(set) var problem:String?
    @Published private(set) var running=false
    @Published private(set) var undo:[AssistantReview]=[]
    private var sender:Task<Void,Never>?
    private var generation=UUID()
    private let archive:URL
    private var loaded=false

    init(storage:ProfileStorage) {archive=storage.directory.appendingPathComponent("AgentHistory.json")}

    func restoreHistory() {
        guard !loaded else {return}
        loaded=true
        do {
            if FileManager.default.fileExists(atPath:archive.path) {
                let info=try archive.resourceValues(forKeys:[.isRegularFileKey,.isSymbolicLinkKey,.fileSizeKey])
                guard info.isRegularFile==true,info.isSymbolicLink != true,(info.fileSize ?? 0)<=8*1024*1024 else {
                    throw WorkbenchError("对话历史不是普通文件或大于 8 MiB。")
                }
                saved=try JSONDecoder().decode([AgentThread].self,from:Data(contentsOf:archive))
            }
        } catch {problem="无法读取对话历史。"}
    }
    private func persist() {
        do {
            let parent=archive.deletingLastPathComponent()
            try FileManager.default.createDirectory(at:parent,withIntermediateDirectories:true,attributes:[.posixPermissions:0o700])
            var data=try JSONEncoder().encode(saved)
            while data.count>7*1024*1024 && saved.count>1 {saved.removeLast();data=try JSONEncoder().encode(saved)}
            try data.write(to:archive,options:.atomic)
            try FileManager.default.setAttributes([.posixPermissions:0o600],ofItemAtPath:archive.path)
        } catch {problem="无法保存本地对话历史。"}
    }
    private func remember(_ options:AssistantOptions) {
        guard options.remember,!current.messages.isEmpty else {return}
        restoreHistory()
        saved.removeAll{$0.id==current.id}
        saved.insert(current,at:0)
        saved=Array(saved.prefix(60))
        persist()
    }
    func remove(_ id:UUID) {
        guard !running else {return}
        saved.removeAll{$0.id==id}
        if current.id==id {newThread()}
        persist()
    }
    func newThread(_ thread:AgentThread?=nil) {
        guard !running else {return}
        current=thread ?? AgentThread(sessionKey:"")
        pendingText="";draftDiagnosis=false;live="";problem=nil;showHistory=false
    }
    func diagnose(_ report:String) {
        guard !running else {return}
        newThread()
        draftDiagnosis=true
        pendingText=String(report.prefix(12000))
        open=true
    }
    func stop() {
        generation=UUID()
        sender?.cancel();sender=nil
        running=false;live=""
    }
    func apply(_ patch:AssistantReview,current prefs:Preferences)throws ->Preferences {
        let result=try patch.result(for:prefs)
        if patch.undo {if !undo.isEmpty {undo.removeLast()}}
        else {
            undo.append(patch)
            if undo.count>20 {undo.removeFirst()}
        }
        return result
    }

    func send(_ options:AssistantOptions) {
        guard options.enabled,!running else {return}
        let text=pendingText.trimmingCharacters(in:.whitespacesAndNewlines)
        guard !text.isEmpty else {return}
        guard text.utf8.count<=32768 else {problem="本次消息超过 32 KiB，请缩短内容。";return}
        guard current.messages.isEmpty || current.sessionKey==options.sessionKey else {
            problem="服务地址或模型已经切换。请新建对话，避免把历史消息发给其他服务。";return
        }
        var args:Parameters
        do {args=try options.request("send",key:AssistantKey.read(options))}
        catch {problem=error.localizedDescription;return}
        if current.messages.isEmpty {
            current.title=String(text.prefix(32)).replacingOccurrences(of:"\n",with:" ")
            current.sessionKey=options.sessionKey
            current.diagnosis=draftDiagnosis
        }
        let message=AgentMessage("user",text)
        var turns:[[String:String]]=[]
        var budget=112*1024
        for item in (current.messages+[message]).reversed().prefix(48) {
            budget-=item.text.utf8.count
            if budget<0 || item.text.utf8.count>32768 {break}
            turns.append(["role":item.role,"text":item.text])
        }
        while turns.last?["role"]=="assistant" {turns.removeLast()}
        args["messages"]=Array(turns.reversed())
        args["diagnosis"]=current.diagnosis
        current.messages.append(message)
        current.messages=Array(current.messages.suffix(100))
        let request=args
        pendingText=""
        problem=nil
        running=true
        let key=UUID()
        generation=key
        sender=Task { [weak self] in
            guard let self else {return}
            defer {
                if generation==key {running=false;sender=nil;live=""}
            }
            do {
                let reply:AgentReply=try await Core.call(.agent,request) { [weak self] text,_ in
                    Task { @MainActor in
                        guard let self,self.generation==key,self.running else {return}
                        self.live+=text
                    }
                }
                guard !Task.isCancelled,generation==key else {return}
                current.messages.append(AgentMessage("assistant",reply.answer,changes:reply.changes))
                current.changed=Date()
                remember(options)
            } catch {
                guard generation==key else {return}
                if current.messages.last?.id==message.id {current.messages.removeLast()}
                if pendingText.isEmpty {pendingText=message.text}
                if !Task.isCancelled {problem=error.localizedDescription}
            }
        }
    }
}
