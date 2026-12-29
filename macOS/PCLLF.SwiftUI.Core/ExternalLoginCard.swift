// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

extension WorkbenchStore {
    func loginExternal(site:LoginSite,approved:ExternalDiscovery,username:String,password:String,remember:Bool,
                       choose:@escaping @MainActor (String)->Void) -> UUID? {
        guard !preview,!locked,nav.accountsVisible,accountMode == .external,
              settings.verificationSites?.contains(site)==true,!username.isEmpty,!password.isEmpty else {return nil}
        let target = nav.accountTarget
        let original = current?.id
        return perform("登录验证服务器") { [self] _ in
            let profiles = try await externalAccounts.signIn(site:site,approved:approved,username:username,
                password:password,remember:remember,previous:externalProfiles,licenseID:nil)
            guard let first=profiles.first else {throw AccountError.invalidProfile}
            saveExternal(profiles)
            if nav.accountsVisible,accountMode == .external,nav.accountTarget == target,current?.id == original {
                choose(first.accountID)
            }
            return "登录完成，已读取 \(profiles.count) 个角色。请选择要使用的角色。"
        }
    }

    func selectExternal(_ role:ExternalProfile,selected:@escaping @MainActor ()->Void = {}) {
        guard !preview,!locked,externalProfiles.contains(role) else {return}
        let target = nav.accountTarget
        let original = workspacePlayerID
        let instance = current?.id
        perform("验证站点角色") { [self] _ in
            _ = try await externalAccounts.select(role)
            try Task.checkCancellation()
            guard nav.accountsVisible,accountMode == .external,nav.accountTarget == target,
                  current?.id == instance,workspacePlayerID == original,externalProfiles.contains(role) else {
                throw CancellationError()
            }
            usePlayer(role.id)
            selected()
            return "已选用 "+role.name
        }
    }

    func removeExternal(_ role:ExternalProfile,revoke:Bool) {
        guard !preview,!locked,externalProfiles.contains(role) else {return}
        perform(revoke ? "注销站点会话":"移除站点账号",cancellable:revoke) { [self] _ in
            try await externalAccounts.remove(role,revoke:revoke)
            forgetExternal(accountID:role.accountID)
            return "已移除外置账号"
        }
    }
}

struct SiteLicensePicker:View {
    @EnvironmentObject private var store:WorkbenchStore
    let profile:ExternalProfile
    private var owner:GameAccount? {store.players.first{$0.id == profile.licenseID}}
    private func change(_ id:String?) {
        guard !store.preview,!store.locked,var profiles = store.settings.externalProfiles,
              let index = profiles.firstIndex(of:profile) else {return}
        profiles[index].licenseID = id
        store.settings.externalProfiles = profiles
    }
    var body:some View {
        Menu {
            Button("试玩 · 禁用多人游戏和聊天") {change(nil)}
            if !store.players.isEmpty {
                Divider()
                Text("选择用于验证游戏使用权的微软账号")
                ForEach(store.players) {account in
                    Button {change(account.id)} label:{
                        if account.id == profile.licenseID {Label(account.name,systemImage:"checkmark")}
                        else {Text(account.name)}
                    }
                }
            } else {Text("可先在正版页登录微软账号")}
        } label:{
            Text(profile.licenseID == nil ? NativeText.localized("游戏权限 · 试玩"):NativeText.localized("使用权 · ")+(owner?.name ?? NativeText.localized("需重新登录")))
                .font(.system(size:12)).lineLimit(1)
        }.fixedSize(horizontal:false,vertical:true).disabled(store.preview || store.locked)
            .help("启动时向微软核实游戏使用权和多人游戏权限。站点不会收到微软账号信息。")
    }
}

struct ExternalLoginCard:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let site:LoginSite
    @Binding var choosingAccount:String?
    @State private var user = ""
    @State private var password = ""
    @State private var remember = true
    @State private var discovery:ExternalDiscovery?
    @State private var confirming = false
    @State private var inspecting:Task<Void,Never>?
    @State private var job:UUID?
    @State private var problem:String?
    private var pending:Bool {job.flatMap{store.job($0)} != nil}
    private var blocked:Bool {store.locked || store.preview || inspecting != nil}
    var body:some View {
        VStack(spacing:10) {
            Image(systemName:"person.badge.key").font(.system(size:26))
                .frame(width:50,height:50).overlay(Circle().strokeBorder(style.border,lineWidth:1.4))
            Text(NativeText.format("登录 {0}",site.name)).font(.system(size:17,weight:.semibold)).lineLimit(1).minimumScaleFactor(0.7)
            Text("只填写这个站点的账号和密码。请勿输入 Microsoft 密码。")
                .font(.system(size:12)).multilineTextAlignment(.center).opacity(0.82)
                .fixedSize(horizontal:false,vertical:true)
            if let problem {
                Text(problem).font(.caption).foregroundStyle(.orange).lineLimit(3)
                    .multilineTextAlignment(.center).help(problem)
            }
            VStack(spacing:8) {
                TextField("站点账号或邮箱",text:$user).glassInput()
                SecureField("站点密码",text:$password).glassInput().onSubmit {inspect()}
                Toggle("在钥匙串保存会话",isOn:$remember).font(.system(size:12))
                    .toggleStyle(.checkbox).frame(maxWidth:.infinity,alignment:.leading)
                    .help("只保存登录会话，不保存密码。取消后，退出启动器时会话会从内存中清除。")
            }.disabled(blocked)
            if inspecting != nil || pending {
                HStack(spacing:10) {
                    ProgressView().controlSize(.small)
                    AccountPill(text:"取消") {
                        inspecting?.cancel()
                        if let job,pending {store.cancel(job)}
                    }
                }
            } else {
                AccountPill(text:"登录并选择角色",primary:true) {inspect()}
                    .disabled(blocked || user.isEmpty || password.isEmpty)
            }
            if let register = discovery?.register,let url = URL(string:register) {
                Button("前往注册") {NSWorkspace.shared.open(url)}.buttonStyle(.link).font(.caption)
            } else if let discovery {
                Text(NativeText.localized("已识别 · ")+discovery.name).font(.caption).lineLimit(1).help(discovery.server)
            } else if inspecting == nil && !pending {
                Button("检查验证地址"){inspect(submit:false)}.buttonStyle(.link).font(.caption).disabled(blocked)
            }
        }.padding(.horizontal,16)
            .animation(style.fade,value:inspecting != nil || pending)
            .alert("确认外置登录接收方",isPresented:$confirming,presenting:discovery) { info in
                Button("取消",role:.cancel){}
                Button("确认登录") {signIn(info)}
            } message:{ info in
                Text(NativeText.format("填写的验证地址\n{0}\n\n账号和密码将仅发送至\n{1}\n\n请核对完整地址。后续会话验证与游戏启动也会使用这个站点，不会向其提供微软凭据。",site.address,info.server))
            }
            .onDisappear {inspecting?.cancel();password = "";user = ""}
    }

    private func inspect(submit:Bool=true) {
        guard !blocked,!submit || (!user.isEmpty && !password.isEmpty) else {return}
        problem = nil
        inspecting = Task {
            defer {inspecting = nil}
            do {
                let info = try await store.externalAccounts.discover(site.address)
                try Task.checkCancellation()
                discovery = info
                confirming = submit
            } catch is CancellationError {}
            catch {problem = error.localizedDescription}
        }
    }

    private func signIn(_ info:ExternalDiscovery) {
        guard !blocked,discovery == info,!password.isEmpty,!user.isEmpty,
              store.settings.verificationSites?.contains(site) == true else {return}
        job = store.loginExternal(site:site,approved:info,username:user,password:password,remember:remember) {identity in
            user=""
            choosingAccount=identity
        }
        password = ""
    }
}
