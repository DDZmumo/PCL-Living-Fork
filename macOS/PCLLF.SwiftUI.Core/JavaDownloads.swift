// SPDX-License-Identifier: MPL-2.0
import SwiftUI

struct JavaPackage:Decodable,Identifiable {
    let id,title,version,file,distribution,architecture,packageType:String
    let major:Int
    let size:Int64
    var taskKey:String {"runtime:"+id}
    var description:String {
        (architecture == "arm64" ? "ARM64":"Intel x64")+" · "+packageType.uppercased() +
            (size > 0 ? " · "+ByteCountFormatter.string(fromByteCount:size,countStyle:.file):"")
    }
    func request(_ root:URL)->Parameters {
        ["action":"package","approved":true,"id":id,"major":major,"version":version,"file":file,"size":size,
         "distribution":distribution,"architecture":architecture,"packageType":packageType,"root":root.path]
    }
}

struct JavaQuery:Hashable {
    static let vendors = [
        ("","全部发行版"),("mojang","Mojang"),("temurin","Eclipse Temurin"),("microsoft","Microsoft OpenJDK"),
        ("zulu","Azul Zulu"),("corretto","Amazon Corretto"),("liberica","BellSoft Liberica"),
        ("semeru","IBM Semeru"),("sap_machine","SAP SapMachine")
    ]
    var major = "21"
    var distribution = ""
    var architecture = "arm64"
    var packageType = ""
    var valid:Bool {Int(major).map{(8...99).contains($0)} ?? false}
    var mojang:Bool {
        ["","mojang"].contains(distribution) && [17,21,25].contains(Int(major) ?? 0) &&
        architecture == "arm64" && packageType != "jdk"
    }
    var request:Parameters {
        ["action":"catalog","major":Int(major) ?? 0,"distribution":distribution,
         "architecture":architecture,"packageType":packageType]
    }
}

struct JavaDownloads:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let back:()->Void
    @State private var query = JavaQuery()
    @State private var showVendors = false
    @State private var packages:[JavaPackage] = []
    @State private var problem:String?
    @State private var loading = false
    @State private var loaded:JavaQuery?
    @State private var request:Task<Void,Never>?
    @State private var generation = UUID()
    @State private var review:JavaPackage?
    private var downloads:[JavaPackage] {query == loaded ? packages:[]}
    private func cancel() {
        request?.cancel()
        generation = UUID()
        loading = false
    }
    private func search(delay:Bool) {
        cancel()
        problem = nil
        packages = []
        loaded = nil
        guard !store.preview,query.valid,query.distribution != "mojang" else {return}
        let token = generation
        let selected = query
        loading = true
        request = Task {
            struct Response:Decodable {let packages:[JavaPackage]}
            defer {if generation == token {loading = false}}
            do {
                if delay {try await Task.sleep(for:.milliseconds(240))}
                let result:Response = try await Core.call(.runtime,selected.request)
                guard generation == token,query == selected,!Task.isCancelled else {return}
                packages = result.packages.sorted {($0.title,$0.packageType,$0.size) < ($1.title,$1.packageType,$1.size)}
                loaded = selected
            } catch {
                if generation == token,!Task.isCancelled {problem = error.localizedDescription}
            }
        }
    }
    private func tile(_ title:String,note:String = "",active:Bool,select:@escaping ()->Void)->some View {
        Button(action:select) {
            VStack(alignment:.leading,spacing:5) {
                HStack(spacing:5) {
                    Text(NativeText.localized(title)).font(.system(size:14,weight:.semibold)).lineLimit(2)
                    Spacer(minLength:2)
                    if active {Image(systemName:"checkmark").font(.system(size:11,weight:.semibold))}
                }
                if !note.isEmpty {Text(NativeText.localized(note)).font(.system(size:11.5)).opacity(0.83).lineLimit(2)}
            }.frame(maxWidth:.infinity,minHeight:note.isEmpty ? 24:56,alignment:.leading).padding(10)
                .background(active ? style.selection:style.paper.opacity(0.25),in:RoundedRectangle(cornerRadius:10))
                .overlay(RoundedRectangle(cornerRadius:10).strokeBorder(active ? style.ink.opacity(0.5):style.border))
        }.buttonStyle(Feedback()).accessibilityAddTraits(active ? .isSelected:[])
    }
    private var versions:some View {
        SettingsGroup(title:"Java 版本") {
            let notes = ["8":"旧版运行环境","17":"1.19 至 1.20.4","21":"1.20.5 至 1.21.x","25":"26.1 及以上"]
            HStack(spacing:8) {
                ForEach(["8","17","21","25"],id:\.self) {id in
                    tile("Java "+id,note:notes[id] ?? "",active:query.major == id){query.major = id}
                }
            }.padding(.vertical,14)
            Divider()
            SettingsRow(title:"其他主版本",note:"请输入 8 至 99 的整数。") {
                TextField("21",text:$query.major).glassInput().frame(width:90)
                    .onSubmit{search(delay:false)}
            }
        }
    }
    private var filters:some View {
        SettingsGroup(title:"发行版与架构") {
            SettingsRow(title:"发行版",note:"从 Mojang 或第三方 OpenJDK 发行版中选择。") {
                Action(title:JavaQuery.vendors.first(where:{$0.0 == query.distribution})?.1 ?? "选择发行版",
                       symbol:showVendors ? "chevron.up":"chevron.down") {
                    withAnimation(style.spring){showVendors.toggle()}
                }
            }
            if showVendors {
                LazyVGrid(columns:Array(repeating:GridItem(.flexible(),spacing:8),count:3),spacing:8) {
                    ForEach(JavaQuery.vendors,id:\.0){key,name in
                        tile(name,active:key == query.distribution) {
                            query.distribution = key
                            withAnimation(style.spring){showVendors = false}
                        }
                    }
                }.padding(.bottom,14).transition(style.motion ? .opacity.combined(with:.offset(y:-6)):.identity)
            }
            Divider()
            SettingsRow(title:"架构",note:"当前游戏使用 ARM64 原生库。Intel x64 运行环境仅供下载和管理。") {
                GlassChoice(title:"架构",selection:$query.architecture,values:["arm64","x64"]) {
                    $0 == "arm64" ? "Apple 芯片 · ARM64":"Intel · x64"
                }
            }
            Divider()
            SettingsRow(title:"包类型",note:"运行游戏只需要 JRE。JDK 还包含开发工具。") {
                GlassChoice(title:"包类型",selection:$query.packageType,values:["","jdk","jre"]) {
                    $0.isEmpty ? "全部":$0.uppercased()
                }
            }
        }
    }
    private var status:String {
        if !query.valid {return "请输入有效的 Java 主版本。"}
        if loading {return "正在查询可用发行版…"}
        if query.distribution == "mojang" {return query.mojang ? "可从 Mojang 官方清单下载。":"Mojang 未提供该组合。"}
        guard loaded == query else {return "点击搜索，或调整筛选条件以查询发行版。"}
        return downloads.isEmpty ? "未找到符合条件的第三方发行版。":"找到 \(downloads.count) 个符合条件的安装包。"
    }
    private var results:some View {
        SettingsGroup(title:"可下载的安装包") {
            SettingsRow(title:status,note:problem ?? "") {
                if loading {ProgressView().controlSize(.small)}
                if query.distribution != "mojang" {
                    Action(title:loading ? "取消":"搜索",prominent:!loading) {
                        if loading {cancel()} else {search(delay:false)}
                    }.disabled(store.preview || !query.valid)
                }
            }
            if query.mojang,let major = Int(query.major) {
                Divider()
                SettingsRow(title:"Mojang Java \(major)",note:"ARM64 · JRE · 官方运行环境") {
                    Action(title:"下载",prominent:true){store.downloadJava(major)}
                        .disabled(store.exclusiveBusy || store.preview || store.isDownloading("java:"+String(major)))
                }
            }
            ForEach(downloads) {package in
                Divider()
                SettingsRow(title:package.title+" · "+package.version,note:package.description) {
                    let installed = store.scan.runtimes.contains{$0.path.contains("/java-\(package.major)-\(package.id)/")}
                    let active = store.isDownloading(package.taskKey)
                    Action(title:active ? "下载中":installed ? "已安装":"开始下载",prominent:!installed){review = package}
                        .disabled(store.exclusiveBusy || store.preview || active || installed)
                }.help(package.file)
            }
        }
    }
    var body:some View {
        HStack(spacing:12) {
            IconAction(symbol:"chevron.left",help:"返回本机 Java",action:back)
            Text("下载 Java").font(.system(size:20,weight:.semibold))
            Spacer()
            Text("macOS").font(.caption).opacity(0.8)
        }.padding(14).frosted(radius:14)
        versions
        filters
        results
            .onChange(of:query){_ in search(delay:true)}
            .onDisappear{cancel()}
            .alert("下载并安装 \(review?.title ?? "Java")？",
                   isPresented:Binding(get:{review != nil},set:{if !$0 {review = nil}}),presenting:review) {package in
                Button("取消",role:.cancel){}
                Button("确认下载"){store.downloadRuntime(package)}
            } message:{package in
                Text("\(package.file)\n\(package.description)\n将验证下载来源与文件校验值，并安装到工作台的运行时目录。")
            }
    }
}
