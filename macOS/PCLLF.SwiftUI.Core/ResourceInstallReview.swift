// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct InstallReviewResult:Decodable {
    struct File:Decodable,Identifiable {
        let project,name,revision,file,version,channel,digest:String
        let size:Int64
        let primary,installed,unverified:Bool
        var id:String {project+"#"+revision}
    }
    struct Problem:Decodable {
        let project,reason:String
    }
    let proof:String
    let files:[File]
    let conflicts,primaryConflicts:[String]
    let skipped,missing:[Problem]
    let incomplete:Bool
    func downloads(primaryOnly:Bool)->[File] {files.filter{!$0.installed && (!primaryOnly || $0.primary)}}
    func automatic(for release:ResourceRelease,project:String)->Bool {
        let pending=downloads(primaryOnly:false)
        guard !incomplete,missing.isEmpty,skipped.isEmpty,conflicts.isEmpty,primaryConflicts.isEmpty,
              !blocked(primaryOnly:false),pending.contains(where:{!$0.primary}),
              files.allSatisfy({!$0.unverified && !$0.digest.isEmpty}),
              files.filter(\.primary).count==1,
              let root=pending.first(where:\.primary),root.project==project,root.revision==release.id
        else {return false}
        return root.digest.lowercased()==(release.sha512 ?? release.sha1)?.lowercased()
    }
    func blocked(primaryOnly:Bool)->Bool {
        let next = downloads(primaryOnly:primaryOnly)
        return next.isEmpty || !files.contains(where:\.primary) ||
            (primaryOnly ? !primaryConflicts.isEmpty:!conflicts.isEmpty || !missing.isEmpty) ||
            next.reduce(Int64(0)){$0+$1.size} > 2*1024*1024*1024
    }
}

struct ReviewTarget:Equatable {
    let root:String
    let volume:String
    let instance:Instance
    let shared:Bool
    let world:String
    let kind:ContentType
    let projects:[String]
    let dependencies,compatibility:Bool
    let policy:String
    var resourceNaming = 1
    var resourceNames:[String:ResourceNameHint] = [:]
    @MainActor func valid(_ store:WorkbenchStore)->Bool {
        store.root.path == root && (store.settings.gameVolume ?? "") == volume &&
        store.isShared(instance.id) == shared && store.scan.instances.contains(instance) &&
        (store.settings.resourceNaming ?? 1) == resourceNaming
    }
    func request(exact:ResourceRelease?)->Parameters {
        let ids = projects.map {id -> Parameters in
            var record:Parameters = ["project":id]
            if let exact {
                record["revision"] = exact.id
                record["sha512"] = exact.sha512
                record["sha1"] = exact.sha1
            }
            return record
        }
        return ["root":root,"gameVolume":volume,"id":instance.id,"shared":shared,
                "version":instance.version,"loader":instance.loader,"kind":kind.key,
                "world":world,"requests":ids,"action":"review","approved":true,
                "checkDependencies":dependencies,"checkCompatibility":compatibility,"policy":policy,
                "resourceNaming":resourceNaming,"resourceNames":resourceNames.mapValues(\.request),
                "useCurseForge":projects.contains(where:{$0.hasPrefix("cf:")})]
    }
}

extension WorkbenchStore {
    @discardableResult
    func installReviewed(_ plan:InstallReviewResult,target:ReviewTarget,exact:ResourceRelease?,primaryOnly:Bool)->Bool {
        guard !preview,!exclusiveBusy,!scanning,target.valid(self),!plan.blocked(primaryOnly:primaryOnly) else {
            show("实例或清单已变化，请重新检查。")
            return false
        }
        var input = target.request(exact:exact)
        input["action"] = "commit"
        input["confirmed"] = true
        input["proof"] = plan.proof
        input["primaryOnly"] = primaryOnly
        let scope = resourceScope(target.instance.id)
        let key = "review:"+scope+"/"+plan.proof
        return perform("下载"+target.kind.rawValue+" · "+target.instance.id,kind:.transfer,key:key,scope:scope,writesGroup:true) { [self] report in
            guard target.valid(self) else {throw WorkbenchError("实例目录或加载器已变化，请重新检查。")}
            let result:PublishedFile = try await Core.call(.completeDependencies,input,report:report)
            resourcesChanged()
            return result.id + (result.warning.flatMap{$0.isEmpty ? nil:" · "+$0} ?? "")
        } != nil
    }
}

struct InstallReviewSheet:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    @Environment(\.dismiss) private var dismiss
    let projects:[Project]
    let kind:ContentType
    var exact:ResourceRelease?
    var initial:Instance?
    var installed:()->Void = {}
    @State private var target = ""
    @State private var world = ""
    @State private var worlds:[Details.World]?
    @State private var selected = Set<String>()
    @State private var dependencies = true
    @State private var compatibility = true
    @State private var policy = "all"
    @State private var remember = true
    @State private var inspecting:Task<Void,Never>?
    @State private var generation = UUID()
    @State private var request:ReviewTarget?
    @State private var plan:InstallReviewResult?
    @State private var error:String?
    @State private var status = ""
    @State private var progress = 0.0
    @State private var trusted = false
    @State private var primaryOnly = false
    @State private var initialized = false
    private var batch:Bool {exact == nil}
    private var checking:Bool {inspecting != nil}
    private var review:Bool {plan != nil}
    private var choices:[Instance] {
        if let initial {return [initial]}
        return store.scan.instances.filter {instance in
            guard instance.ready || instance.needsJava,!instance.version.isEmpty else {return false}
            if kind != .mod && kind != .shader {return true}
            return ["Fabric ","Forge ","NeoForge "].contains(where:instance.loader.hasPrefix)
        }
    }
    private var item:Instance? {choices.first{$0.id == target}}
    private var selectedWorld:Bool {kind != .datapack || worlds?.contains(where:{$0.id==world}) == true}
    private var step:Int {review ? 2:checking ? 1:0}
    private var header:some View {
        HStack(spacing:8) {
            Text(batch ? NativeText.format("批量下载{0}",NativeText.localized(kind.rawValue)):NativeText.localized("下载 Mod")).font(.system(size:19,weight:.semibold))
            Spacer()
            ForEach((batch ? 0:1)..<3,id:\.self) {number in
                let active = step >= number
                HStack(spacing:6) {
                    Text(String(number+(batch ? 1:0))).font(.system(size:11,weight:.semibold))
                        .frame(width:20,height:20).background(active ? style.ink:style.selection,in:Circle())
                        .foregroundStyle(active ? style.paper:style.ink)
                    Text(NativeText.localized(["选择实例","检查兼容","确认下载"][number])).font(.system(size:12.5,weight:.medium))
                }.opacity(active ? 1:0.64)
                if number<2 {Capsule().fill(style.border).frame(width:18,height:2)}
            }
        }
    }

    var body:some View {
        VStack(alignment:.leading,spacing:14) {
            header
            if let item {
                Text(item.title+" · "+item.localizedSubtitle+(store.isShared(item.id) ? NativeText.localized(" · 共用游戏目录"):""))
                    .font(.system(size:12)).opacity(0.82).lineLimit(1).truncationMode(.middle)
            }
            if let error {Text(error).font(.callout).foregroundStyle(.orange).fixedSize(horizontal:false,vertical:true)}
            if let plan {
                InstallReviewList(plan:plan,projects:projects,mod:kind == .mod,primaryOnly:$primaryOnly,
                                  dependencies:dependencies,compatibility:compatibility)
                if kind == .mod || batch {
                    Toggle("记住此次检查选项和版本偏好",isOn:$remember).toggleStyle(WorkbenchCheckBox()).font(.callout)
                }
                Toggle(kind == .map || kind == .datapack ? "我信任所选资源及其中的数据包和命令":"我已核对清单并信任所选来源",
                       isOn:$trusted).toggleStyle(WorkbenchCheckBox()).font(.callout)
            } else if checking {
                Spacer()
                VStack(spacing:14) {
                    BlockLoader().frame(width:50,height:50)
                    Text(NativeText.message(status)).font(.system(size:14,weight:.medium))
                    ProgressView(value:progress).frame(width:360)
                    Text("当前仅读取文件信息，确认后才会安装。").font(.callout).opacity(0.8)
                    if kind == .mod && compatibility {
                        Action(title:"跳过在线兼容性检测"){cancel();compatibility = false;inspect()}
                    }
                }.frame(maxWidth:.infinity)
                Spacer()
            } else {configuration}
            HStack(spacing:10) {
                Action(title:checking ? "取消检查":"取消下载") {
                    if checking {cancel()} else {dismiss()}
                }.keyboardShortcut(.cancelAction)
                Spacer()
                if let plan,let request {
                    Action(title:"返回修改") {self.plan = nil;trusted = false;error = nil}
                    let count = plan.downloads(primaryOnly:primaryOnly).count
                    Action(title:primaryOnly && kind == .mod ? "仅安装主模组":"确认安装 \(count) 个文件",
                           symbol:"arrow.down.to.line",prominent:true) {commit(plan,request)}
                        .disabled(!trusted || plan.blocked(primaryOnly:primaryOnly) || !request.valid(store) || store.exclusiveBusy)
                } else if !checking {
                    Action(title:"检查兼容性",symbol:"checklist",prominent:true){inspect()}
                        .disabled(store.preview || store.exclusiveBusy || item == nil || !selectedWorld || !(1...128).contains(selected.count))
                }
            }
        }.padding(22).frame(width:676,height:532)
        .foregroundStyle(style.ink).background(style.paper).environment(\.colorScheme,style.dark ? .dark:.light)
        .animation(style.spring,value:step)
        .onAppear {
            guard !initialized else {return}
            initialized = true
            target = initial?.id ?? choices.first(where:{$0.id == store.current?.id})?.id ?? choices.first?.id ?? ""
            selected = Set(projects.prefix(128).map(\.id))
            dependencies = store.settings.downloadModDependencies ?? true
            compatibility = store.settings.downloadModCompatibility ?? true
            policy = store.settings.downloadReleasePolicy ?? "all"
            if !batch {inspect()}
        }
        .onDisappear {cancel()}
        .onChange(of:primaryOnly){_ in trusted = false}
        .task(id:target) {
            guard kind == .datapack,let item,!store.preview else {return}
            worlds = nil;world = "";error = nil
            do {
                let response:Details = try await Core.call(.inspect,["root":store.root.path,"gameVolume":store.settings.gameVolume ?? "",
                    "id":item.id,"shared":store.isShared(item.id)])
                guard !Task.isCancelled else {return}
                worlds = response.worlds
            } catch let failure {if !Task.isCancelled {self.error = failure.localizedDescription}}
        }
    }

    private var configuration:some View {
        VStack(alignment:.leading,spacing:10) {
            if choices.isEmpty {
                Text(kind == .mod ? "当前游戏目录中没有可用的模组实例。":"没有兼容的实例。").foregroundStyle(.orange)
            } else {
                if batch {
                    DownloadChoice(label:"目标实例",value:$target,options:choices.map(\.id),title:{id in
                        guard let choice = choices.first(where:{$0.id == id}) else {return "请选择实例"}
                        return choice.title+" · "+choice.subtitle
                    })
                    if kind == .datapack {
                        DownloadChoice(label:"目标存档",value:$world,options:[""]+(worlds ?? []).map(\.id)) {id in
                            guard let match = worlds?.first(where:{$0.id==id}) else {
                                return worlds == nil ? "正在读取存档…":worlds?.isEmpty == true ? "此实例没有可用的存档":"请选择存档"
                            }
                            return match.name+" · "+match.id
                        }
                    }
                    HStack {
                        Text("版本偏好")
                        Picker("版本偏好",selection:$policy) {
                            Text("优先正式版").tag("all")
                            Text("仅正式版").tag("release")
                            Text("接受测试版").tag("beta")
                        }.pickerStyle(.segmented).labelsHidden()
                    }
                }
                if kind == .mod {
                    HStack(spacing:14) {
                        Toggle("检查必需前置",isOn:$dependencies)
                        Toggle("在线读取模组声明",isOn:$compatibility)
                    }.toggleStyle(WorkbenchCheckBox())
                    Text("读取平台的文件声明并与本地模组比较，不会向平台上传本地模组。下载后仍会复核冲突。")
                        .font(.caption).opacity(0.8).fixedSize(horizontal:false,vertical:true)
                }
            }
            HStack {
                Text("已选 \(selected.count) / \(projects.count) 个项目").fontWeight(.medium)
                Spacer()
                if batch && projects.count>1 {
                    Button(selected.isEmpty ? "选择前 128 个":"清空选择") {
                        selected = selected.isEmpty ? Set(projects.prefix(128).map(\.id)):[]
                    }.buttonStyle(Feedback())
                }
            }
            ScrollView {
                LazyVStack(alignment:.leading,spacing:4) {
                    ForEach(projects) {project in
                        Button {
                            if selected.contains(project.id) {selected.remove(project.id)}
                            else if selected.count<128 {selected.insert(project.id)}
                        } label:{
                            HStack {
                                Image(systemName:selected.contains(project.id) ? "checkmark.square.fill":"square")
                                Text(project.title).lineLimit(1)
                                Spacer()
                                Text(project.platformTitle).font(.caption).opacity(0.8)
                            }.padding(9).background(style.selection,in:RoundedRectangle(cornerRadius:8))
                        }.buttonStyle(Feedback()).disabled(!batch)
                    }
                }
            }
        }
    }

    private func cancel() {
        generation = UUID()
        inspecting?.cancel()
        inspecting = nil
    }
    private func inspect() {
        guard let item,!store.preview,!store.exclusiveBusy,selectedWorld,!checking else {return}
        let ids = projects.map(\.id).filter(selected.contains)
        guard !ids.isEmpty,ids.count<=128 else {return}
        var next = ReviewTarget(root:store.root.path,volume:store.settings.gameVolume ?? "",instance:item,
            shared:store.isShared(item.id),world:world,kind:kind,projects:ids,
            dependencies:kind == .mod && dependencies,compatibility:kind == .mod && compatibility,policy:policy)
        next.resourceNaming = store.settings.resourceNaming ?? 1
        for project in projects where selected.contains(project.id) {
            next.resourceNames[project.id] = project.resourceHint
        }
        let key = UUID()
        generation = key
        progress = 0
        trusted = false
        error = nil
        status = "正在检查版本和文件…"
        inspecting = Task {
            defer {if generation == key {inspecting = nil}}
            do {
                let result:InstallReviewResult = try await Core.call(.completeDependencies,next.request(exact:exact)) {label,value in
                    Task { @MainActor in
                        if generation == key {status = label;progress = value}
                    }
                }
                guard generation == key,!Task.isCancelled else {return}
                guard next.valid(store) else {throw WorkbenchError("实例已变化，请重新选择。")}
                request = next
                primaryOnly = kind == .mod && !dependencies
                if let exact,projects.count==1,let project=projects.first,kind == .mod,
                   dependencies,compatibility,store.settings.installVerifiedDependencies==true,
                   result.automatic(for:exact,project:project.id),
                   store.installReviewed(result,target:next,exact:exact,primaryOnly:false) {
                    dismiss()
                    installed()
                    return
                }
                plan = result
            } catch let failure {if !Task.isCancelled,generation == key {self.error = failure.localizedDescription}}
        }
    }
    private func commit(_ result:InstallReviewResult,_ target:ReviewTarget) {
        guard trusted,store.installReviewed(result,target:target,exact:exact,primaryOnly:primaryOnly) else {return}
        if remember {
            var settings = store.settings
            if kind == .mod {
                settings.downloadModDependencies = dependencies
                settings.downloadModCompatibility = compatibility
            }
            if batch {settings.downloadReleasePolicy = policy}
            store.settings = settings
        }
        dismiss()
        installed()
    }
}

struct InstallReviewList:View {
    @Environment(\.workbench) private var style
    let plan:InstallReviewResult
    let projects:[Project]
    let mod:Bool
    @Binding var primaryOnly:Bool
    let dependencies,compatibility:Bool
    private var count:Int {plan.files.filter{!$0.primary && !$0.installed}.count}
    private var present:Int {plan.files.filter(\.installed).count}
    private func label(_ title:String,_ color:Color)->some View {
        Text(NativeText.localized(title)).font(.system(size:11.5,weight:.medium)).padding(.horizontal,8).padding(.vertical,4)
            .background(color.opacity(0.16),in:Capsule()).lineLimit(1)
    }
    private func title(_ project:String)->String {
        projects.first(where:{$0.id == project})?.title ?? project
    }
    private func row(_ item:InstallReviewResult.File)->some View {
        let skipped = primaryOnly && !item.primary && !item.installed
        return HStack(spacing:8) {
            Image(systemName:item.installed ? "checkmark.circle":skipped ? "minus.circle":"arrow.down.circle")
                .foregroundStyle(item.installed ? .green:skipped ? Color.secondary:.blue)
            VStack(alignment:.leading,spacing:4) {
                Text(item.primary ? title(item.project):item.name).font(.system(size:13.5,weight:.medium)).lineLimit(1)
                Text(item.file+" · "+item.channel+" · "+ByteCountFormatter.string(fromByteCount:item.size,countStyle:.file))
                    .lineLimit(1).truncationMode(.middle).font(.caption).opacity(0.84)
            }
            Spacer(minLength:0)
            if item.unverified && !skipped {label("下载后复核",.orange)}
            label(item.installed ? "已安装":skipped ? "手动处理":item.primary ? "将安装":"将补齐",skipped ? .orange:.blue)
        }.padding(9).background(style.ink.opacity(0.055),in:RoundedRectangle(cornerRadius:9))
            .help(item.version+"\n"+item.file+"\n"+item.digest)
    }
    private func problems(_ entries:[InstallReviewResult.Problem],label:String)->some View {
        ForEach(Array(entries.enumerated()),id:\.offset) {_,entry in
            Text(label+" · "+title(entry.project)+"\n"+entry.reason)
                .font(.system(size:12.5)).fixedSize(horizontal:false,vertical:true)
                .foregroundStyle(.orange).textSelection(.enabled)
        }
    }
    var body:some View {
        let next = plan.downloads(primaryOnly:primaryOnly)
        let blocked = plan.blocked(primaryOnly:primaryOnly)
        let conflicts = primaryOnly ? plan.primaryConflicts:plan.conflicts
        VStack(alignment:.leading,spacing:10) {
            HStack(spacing:8) {
                label("待安装 \(next.count) 个文件",.blue)
                if mod && !primaryOnly && count>0 {label("补齐 \(count) 个前置",.blue)}
                if present>0 {label("已有 \(present) 个",.green)}
                if !plan.skipped.isEmpty {label("跳过 \(plan.skipped.count) 个",.orange)}
                Spacer(minLength:0)
                Text(ByteCountFormatter.string(fromByteCount:next.reduce(0){$0+$1.size},countStyle:.file))
                    .font(.system(size:13,weight:.semibold)).monospacedDigit()
            }
            if mod && dependencies && (count>0 || !plan.missing.isEmpty || !plan.conflicts.isEmpty) {
                WorkbenchSegments(title:"安装方式",selection:$primaryOnly,entries:[(false,"安装并补全"),(true,"仅安装主模组")])
            }
            if primaryOnly {
                Text("必需的前置需要手动安装，缺少前置可能导致游戏无法启动。")
                    .font(.callout).foregroundStyle(.orange)
            } else if mod && (!compatibility || plan.incomplete || next.contains(where:\.unverified)) {
                Text("部分声明尚未核实，下载后会复查。确认冲突的文件不会写入实例。")
                    .font(.callout).foregroundStyle(.orange)
            }
            if blocked && conflicts.isEmpty && plan.missing.isEmpty {
                Text(next.isEmpty ? "没有待安装的文件。":"请减少项目数量后重试。").font(.callout)
            }
            ScrollView {
                LazyVStack(alignment:.leading,spacing:7) {
                    ForEach(Array(conflicts.enumerated()),id:\.offset) {_,message in
                        Text(message).font(.system(size:12.5)).fixedSize(horizontal:false,vertical:true)
                            .textSelection(.enabled).foregroundStyle(.red)
                    }
                    problems(plan.missing,label:"需手动核对")
                    problems(plan.skipped,label:"跳过")
                    ForEach(plan.files.filter(\.primary)) {row($0)}
                    if plan.files.contains(where:{!$0.primary}) {
                        Text("需要的前置").font(.system(size:13,weight:.semibold)).padding(.top,4)
                        ForEach(plan.files.filter{!$0.primary}) {row($0)}
                    }
                }.padding(.trailing,6)
            }
        }
    }
}
