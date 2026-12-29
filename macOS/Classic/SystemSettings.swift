// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit
import UniformTypeIdentifiers

struct SystemSettings:View {
    @EnvironmentObject private var desk:Desk
    let page = "PageSetupSystem"
    var body:some View {
        LFScroll {
            if !desk.prefs.modern || desk.areaSettings=="ItemDownload" {
                LFCard(classic.title(page,"CardDownloadSettings","下载")){
                    VStack(alignment:.leading,spacing:7){
                        FieldLine(name:"文件下载源"){
                            Picker("文件下载源",selection:$desk.prefs.downloadSource){
                                Text("尽量使用镜像源").tag(0)
                                Text("优先使用官方源，在加载缓慢时换用镜像源").tag(1)
                                Text("尽量使用官方源").tag(2)
                            }.labelsHidden()
                        }
                        FieldLine(name:"下载线程数"){
                            Slider(value:Binding(get:{Double(desk.prefs.downloadThreads)},set:{desk.prefs.downloadThreads=Int($0)}),in:4...48,step:1)
                            Text("\(desk.prefs.downloadThreads)").monospacedDigit().frame(width:30)
                        }
                        Link("下载镜像由 BMCLAPI 提供",destination:URL(string:"https://bmclapidoc.bangbang93.com/")!)
                            .font(.system(size:12))
                        FieldLine(name:"版本列表源"){Text("Mojang")}
                        FieldLine(name:"目标文件夹") {
                            Text(desk.preview ? "~/Library/Application Support/PCL Living Fork/.minecraft":desk.installLayout.game.shortPath).lineLimit(1).truncationMode(.middle).textSelection(.enabled)
                            GlyphButton("folder","打开文件夹"){desk.openFolder(desk.installLayout.game)}
                            ActionButton("选择"){desk.change(.library)}
                        }
                    }
                }
            }
            if !desk.prefs.modern || desk.areaSettings=="ItemBackup" {
                LFCard(classic.title(page,"CardBackupSettings","世界备份与环境还原点")){
                    VStack(alignment:.leading,spacing:9){
                        Text("存档自动备份 · 全局默认").font(.system(size:12,weight:.medium))
                        LFCheck(title:"正常退出游戏后自动备份有变动的世界",on:$desk.prefs.autoWorldBackup)
                        FieldLine(name:"保留策略"){Text("全部保留")}
                        Divider().padding(.vertical,3)
                        Text("环境还原点 · 全局默认").font(.system(size:12,weight:.medium))
                        HistorySettings()
                        FieldLine(name:"存储位置") {
                            Text(desk.layout.backup.shortPath).lineLimit(1).truncationMode(.middle)
                            ActionButton("打开文件夹"){desk.openFolder(desk.layout.backup)}
                        }
                    }
                }
            }
            if !desk.prefs.modern || desk.areaSettings=="ItemDownload" {
                LFCard(classic.title(page,"CardCommunity","社区资源")){
                    VStack(alignment:.leading,spacing:10){
                        LFCheck(title:"启动游戏前检查模组依赖",on:$desk.prefs.launchModDependencyCheck)
                        LFCheck(title:"自动补全模组依赖",on:$desk.prefs.launchModDependencyAutoFill)
                            .disabled(!desk.prefs.launchModDependencyCheck)
                    }
                }
            }
            if !desk.prefs.modern || desk.areaSettings=="ItemSystem" {
                LFCard(classic.title(page,"CardAccessibility","辅助功能")){
                    FieldLine(name:"游戏语言"){
                        LFCheck(title:classic.title(page,"CheckHelpChinese","自动设置为中文"),on:$desk.prefs.useChinese)
                    }
                }
                LFCard(classic.title(page,"CardLauncherSettings","启动器")){
                    VStack(alignment:.leading,spacing:12){
                        FieldLine(name:"缓存文件夹"){
                            Text(desk.layout.cache.shortPath).lineLimit(1).truncationMode(.middle)
                            GlyphButton("folder","打开文件夹"){desk.openFolder(desk.layout.cache)}
                        }
                        HStack {
                            ActionButton(classic.title(page,"BtnSystemSettingExp","导出设置")){exportSettings()}
                            ActionButton(classic.title(page,"BtnSystemSettingImp","导入设置")){importSettings()}.disabled(!desk.canChange)
                        }
                    }
                }
            }
        }
    }
    func exportSettings(){
        let panel = NSSavePanel()
        panel.nameFieldStringValue = "PCLLF.json";panel.allowedContentTypes = [.json]
        guard panel.runModal() == .OK,let to = panel.url else {return}
        desk.orReport {
            try desk.prefs.portable().write(to:to,options:.atomic)
            desk.notify("设置导出成功。")
        }
    }
    func importSettings(){
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.json]
        guard panel.runModal() == .OK,let from = panel.url else {return}
        desk.orReport {
            let changes = try from.json(1024*1024)
            let new = try desk.prefs.imported(changes)
            guard desk.confirm("导入设置","将应用文件中的外观、启动和下载偏好。保存的账号、实例和目录不会更改。",ok:"导入") else {return}
            desk.prefs = new;desk.rescan();desk.notify("设置导入成功。")
        }
    }
}
extension Preferences {
    // A preferences export is not a profile backup. Exclude account IDs, device IDs, Java commands,
    // directory paths, offline names, server information and anything which automatically writes to disk.
    private static var sharedKeys:Set<String> {
        ["modern","downloadThreads","downloadSource","ram","width","height","light","launchShowLog","launchModDependencyCheck","launchModDependencyAutoFill",
         "launchAutoRam","uiBackgroundMode","workbenchBackgroundOpacity","uiBackgroundOpacity","uiBackgroundBlur","uiPanelOpacity","nativeGlass","uiAnimation",
         "windowOpacity","backgroundFit","reduceClosing","musicVolume","randomMusic","fullScreen","closeOnLaunch",
         "showRecentWorlds","showInstalled","autoRepair","autoJava","garbageCollector"]
    }
    func portable() throws -> Data {
        var content = try parseObject(JSONEncoder().encode(self)).filter{Self.sharedKeys.contains($0.key)}
        content["PCLLF"] = 1
        return try JSONSerialization.data(withJSONObject:content,options:[.prettyPrinted,.sortedKeys])
    }
    func imported(_ data:Object) throws -> Self {
        guard data.num("PCLLF")==1 else {throw Issue("不支持的设置文件。")}
        var all = try parseObject(JSONEncoder().encode(self))
        for (key,value) in data where Self.sharedKeys.contains(key) {all[key] = value}
        let result = try JSONDecoder().decode(Self.self,from:JSONSerialization.data(withJSONObject:all))
        guard (0...2).contains(result.downloadSource),(4...48).contains(result.downloadThreads),
              (1024...Self.maxRAM).contains(result.ram),(640...7680).contains(result.width),(480...4320).contains(result.height),
              (0...1).contains(result.uiBackgroundMode),(0...1000).contains(result.workbenchBackgroundOpacity),(0...1000).contains(result.uiBackgroundOpacity),(0...40).contains(result.uiBackgroundBlur),
              (0...1000).contains(result.uiPanelOpacity),(400...1000).contains(result.windowOpacity),(0...12).contains(result.backgroundFit),
              (0...1).contains(result.musicVolume),(0...4).contains(result.garbageCollector) else {throw Issue("有设置项超出有效范围。")}
        return result
    }
}

struct UpstreamBuild:Identifiable,Decodable,Sendable {
    let tag_name:String
    let name:String?
    let html_url:String
    let prerelease:Bool
    let draft:Bool
    var id:String {tag_name}
    var title:String {name?.word ?? tag_name}
    var valid:Bool {
        html_url.hasPrefix("https://github.com/DDZmumo/PCL-Living-Fork/releases/tag/") && !draft
    }
    static func load(_ layout:Layout) async throws -> [Self] {
        let url = URL(string:"https://api.github.com/repos/DDZmumo/PCL-Living-Fork/releases?per_page=50")!
        var request = URLRequest(url:url,timeoutInterval:15)
        request.setValue("application/vnd.github+json",forHTTPHeaderField:"Accept")
        let (data,response) = try await HTTP.session.data(for:request)
        guard (response as? HTTPURLResponse)?.statusCode == 200,data.count<12*1024*1024 else {throw Issue("无法读取 GitHub 发布列表，请稍后重试。")}
        let list = try JSONDecoder().decode([Self].self,from:data).filter(\.valid)
        if !list.isEmpty {try data.write(to:layout.cache.confined("upstream-releases.json"),options:.atomic)}
        return list
    }
    static func cached(_ layout:Layout) -> [Self] {
        guard let file = try? layout.cache.confined("upstream-releases.json"),file.exists,file.bytes<12*1024*1024 else {return []}
        return (try? JSONDecoder().decode([Self].self,from:Data(contentsOf:file)).filter(\.valid)) ?? []
    }
}
struct LauncherUpdatePage:View {
    @EnvironmentObject var desk:Desk
    @State private var versions = [UpstreamBuild]()
    @State private var search = ""
    @State private var failure = ""
    @State private var checking = false
    let page = "PageSetupUpdate"
    var releases:[UpstreamBuild] {
        versions.filter{(desk.prefs.updatePrerelease || !$0.prerelease) && (search.isEmpty || ($0.title+$0.id).localizedCaseInsensitiveContains(search))}
    }
    var body:some View {
        LFScroll {
            LFCard(classic.title(page,"CardLauncherUpdate","启动器更新")){
                VStack(alignment:.leading,spacing:9){
                    HStack(spacing:10) {
                        ClassicItemImage(key:"Branding/PCLLF.png",size:42)
                        Text("PCL Living Fork").font(.system(size:16,weight:.semibold))
                        Text(Product.version).foregroundStyle(.secondary)
                    }
                    FieldLine(name:"更新源"){Text("GitHub Releases")}
                    FieldLine(name:"更新通道"){
                        Picker("更新通道",selection:$desk.prefs.updatePrerelease){
                            Text("仅接收正式版").tag(false);Text("接收正式版和预发布版").tag(true)
                        }.labelsHidden()
                    }
                    LFCheck(title:classic.title(page,"CheckAutoUpdate","自动检查更新"),on:$desk.prefs.checkForUpdates)
                    HStack(spacing:10){
                        ActionButton("检查更新",primary:true){check()}.disabled(checking)
                        ActionButton("打开发布页"){desk.openLink("https://github.com/DDZmumo/PCL-Living-Fork/releases")}
                        if checking {ProgressView().controlSize(.small)}
                    }
                    Text("这里显示上游版本。Windows 安装包不能更新当前的 macOS 兼容版。")
                        .font(.system(size:12)).foregroundStyle(.secondary)
                    if !failure.isEmpty {Text(failure).foregroundStyle(Palette(light:desk.isLight).warning)}
                }
            }
            LFCard(classic.title(page,"CardVersions","版本列表")){
                SearchBox(prompt:"搜索启动器版本号 / 发布名称",text:$search).padding(.bottom,8)
                if releases.isEmpty {Text(checking ? "正在检查更新":classic.title(page,"HintStatus","检查当前通道的可用版本。")).foregroundStyle(.secondary).padding(.vertical,5)}
                else {
                    ForEach(releases) {release in
                        LFListRow(label:release.title,icon:"IconButtonOpen",detail:release.id+(release.prerelease ? " · 预发布版":""),height:49){desk.openLink(release.html_url)}
                    }
                }
            }
        }.onAppear {
            if !desk.preview {versions = UpstreamBuild.cached(desk.layout)}
            if versions.isEmpty {versions = [UpstreamBuild(tag_name:"v1.8.3",name:"PCL Living Fork 1.8.3",html_url:Product.upstream,prerelease:false,draft:false)]}
        }
    }
    func check(){
        guard !checking else {return}
        checking = true;failure = ""
        Task {
            defer{checking = false}
            do {versions = try await UpstreamBuild.load(desk.layout)}
            catch {failure = localError(error)}
        }
    }
}
@MainActor extension Desk {
    func automaticUpdateCheck(){
        guard !preview,prefs.checkForUpdates else {return}
        Task {
            guard let entries = try? await UpstreamBuild.load(layout),
                  let first = entries.first(where:{prefs.updatePrerelease || !$0.prerelease}),
                  first.id.trimmingCharacters(in:CharacterSet(charactersIn:"vV")).compare(Product.version,options:.numeric) == .orderedDescending else {return}
            notify("上游已发布 \(first.id)，可在设置 → 更新中查看。")
        }
    }
}
