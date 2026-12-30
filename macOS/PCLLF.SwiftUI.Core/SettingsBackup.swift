// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI
import UniformTypeIdentifiers
import Darwin

/// Deliberately export a small, versioned schema. Adding a new preference never
/// makes it shareable implicitly. In particular credentials, command approvals,
/// endpoints, paths, automatic-install consent and player identifiers stay local.
struct SettingsPreview:Identifiable {
    let id=UUID()
    let before:Preferences
    let after:Preferences
    let names:[String]
    private static let keys=[
        "theme":"外观主题","visualPreset":"视觉效果","effects":"界面动画","expanded":"展开侧栏",
        "skipWindowMotion":"窗口动效","transparency":"面板不透明度","material":"面板磨砂","liquidGlass":"液态玻璃",
        "selectionTone":"选中颜色","pictureOpacity":"背景不透明度","pictureBlur":"背景模糊","pictureFit":"背景布局",
        "gameWindowSize":"游戏窗口模式","width":"窗口宽度","height":"窗口高度","memory":"内存",
        "launcherVisibility":"启动器可见性","openLog":"启动日志","checkDependencies":"模组检查",
        "showRecent":"最近世界","language":"界面语言","autoSelect":"安装后选择","snapshots":"显示快照",
        "resourcePageSize":"资源分页","parallelTransfers":"并行任务","transfers":"下载源和限速",
        "defaultIsolation":"新建版本隔离","showModBanner":"模组更新提醒",
        "modTitleStyle":"模组列表显示","resourceNaming":"资源文件名","noticeLevel":"公告偏好",
        "firstChinese":"初次启动语言","motionRate":"动画速度"
    ]
    private static func fields(_ prefs:Preferences)throws ->Parameters {
        guard let object=try JSONSerialization.jsonObject(with:JSONEncoder().encode(prefs)) as? Parameters else {
            throw WorkbenchError("无法读取工作台偏好。")
        }
        return object
    }
    static func export(_ prefs:Preferences,to file:URL)throws {
        guard file.isFileURL,!FileManager.default.fileExists(atPath:file.path) else {throw WorkbenchError("请选择新的文件名。")}
        let object=try fields(prefs)
        let values=Dictionary(uniqueKeysWithValues:keys.keys.map{($0,object[$0] ?? NSNull())})
        let bytes=try JSONSerialization.data(withJSONObject:["format":"PCLLF-macOS","schema":1,"values":values],
                                             options:[.sortedKeys,.prettyPrinted,.withoutEscapingSlashes])
        try bytes.write(to:file,options:.withoutOverwriting)
    }
    static func read(_ url:URL,current:Preferences)throws ->Self {
        guard url.isFileURL else {throw WorkbenchError("请选择本机设置文件。")}
        let fd=Darwin.open(LaunchCommand.absolutePath(url),
                           O_RDONLY|O_NOFOLLOW_ANY|O_CLOEXEC|O_NONBLOCK)
        guard fd>=0 else {throw WorkbenchError("无法打开文件。")}
        let handle=FileHandle(fileDescriptor:fd,closeOnDealloc:true)
        defer {try? handle.close()}
        var statBuffer=stat()
        guard fstat(fd,&statBuffer)==0,statBuffer.st_mode & S_IFMT == S_IFREG,
              statBuffer.st_size>0,statBuffer.st_size<131072,let data=try handle.read(upToCount:131072),
              data.count==statBuffer.st_size else {throw WorkbenchError("设置文件大小或格式无效。")}
        return try decode(data,current:current)
    }
    static func decode(_ data:Data,current:Preferences)throws ->Self {
        guard data.count<131072,
              let object=try JSONSerialization.jsonObject(with:data) as? Parameters,
              object["format"] as? String=="PCLLF-macOS",let schema=object["schema"] as? NSNumber,
              CFGetTypeID(schema) != CFBooleanGetTypeID(),schema==1,
              let values=object["values"] as? Parameters,!values.isEmpty,values.keys.allSatisfy({keys[$0] != nil}) else {
            throw WorkbenchError("请选择 Mac 工作台导出的设置 JSON。")
        }
        let original=try fields(current)
        var merged=original
        for (key,value) in values {merged[key]=value}
        let prefs=try JSONDecoder().decode(Preferences.self,from:JSONSerialization.data(withJSONObject:merged))
        let transfer=prefs.transfers ?? TransferPreferences()
        guard (0...1).contains(prefs.transparency),(0...1).contains(prefs.pictureOpacity ?? 1),
              (0...40).contains(prefs.pictureBlur ?? 0),
              prefs.selectionTone==prefs.selectionTone?.normalized,
              (1...6).contains(prefs.parallelTransfers ?? 3),(0...16).contains(transfer.threads),(0...42).contains(transfer.speed),
              (240...16384).contains(prefs.width),(240...16384).contains(prefs.height),
              (0.25...3).contains(prefs.motionRate ?? 1),
              prefs.memory==0 || (1024...Preferences.memoryLimit).contains(prefs.memory),
              [15,30,40,60,80,100].contains(prefs.resourcePageSize ?? 30),
              (0...4).contains(prefs.resourceNaming ?? 1),(0...1).contains(prefs.modTitleStyle ?? 0),
              ["zh-Hans","en","system"].contains(prefs.language ?? "system"),
              WindowSize(rawValue:prefs.gameWindowSize ?? WindowSize.standard.rawValue) != nil,
              LauncherVisibility(rawValue:prefs.launcherVisibility ?? LauncherVisibility.keep.rawValue) != nil else {
            throw WorkbenchError("设置值超出本机支持的范围。")
        }
        let normalized=try fields(prefs)
        let changes=values.keys.filter {key in
            !(NSDictionary(dictionary:["value":original[key] ?? NSNull()]).isEqual(to:["value":normalized[key] ?? NSNull()]))
        }.compactMap{keys[$0]}.sorted()
        return Self(before:current,after:prefs,names:changes)
    }

    func commit(_ store:ProfileStorage,current:Preferences)throws ->Preferences {
        guard before==current else {throw WorkbenchError("偏好在预览后发生变化，请重新导入。")}
        let folder=store.directory.appendingPathComponent("SettingsBackups",isDirectory:true)
        if !FileManager.default.fileExists(atPath:folder.path) {
            try FileManager.default.createDirectory(at:folder,withIntermediateDirectories:true,attributes:[.posixPermissions:0o700])
        }
        guard try folder.resourceValues(forKeys:[.isSymbolicLinkKey]).isSymbolicLink != true else {
            throw WorkbenchError("无法安全保存设置备份。")
        }
        try Self.export(current,to:folder.appendingPathComponent("before-import-"+UUID().uuidString+".json"))
        try store.save(after)
        return after
    }
}

enum AnnouncementLevel:String,CaseIterable,Codable {
    case all="显示所有公告",important="仅显示重要通知",off="关闭所有公告"
}

struct SettingsFileRow:View {
    @EnvironmentObject private var store:WorkbenchStore
    @State private var review:SettingsPreview?
    var body:some View {
        SettingsRow(title:"设置文件",note:"仅迁移界面、启动和下载偏好。密钥、账号、路径、自动安装许可、音乐与命令不会随文件分享。") {
            HStack(spacing:8) {
                Action(title:"导出设置"){write()}
                Action(title:"导入设置"){read()}.disabled(!store.writable)
            }.disabled(store.locked || store.preview)
        }.alert(item:$review) {info in
            Alert(title:Text("导入 \(info.names.count) 项设置？"),
                  message:Text(info.names.map{NativeText.localized($0)}.joined(separator:NativeText.active == "en" ? ", ":"、")+NativeText.localized("\n当前可迁移选项将在 SettingsBackups 中留档。")),
                  primaryButton:.default(Text("确认导入")){
                    do {
                        guard !store.locked,store.writable else {throw WorkbenchError("请确认设置可以写入并等待任务完成。")}
                        store.settings=try info.commit(store.storage,current:store.settings)
                        store.settingsRevision += 1
                        store.schedule()
                        store.show("设置已导入")
                    } catch {store.failure=Message(text:error.localizedDescription)}
                  },secondaryButton:.cancel(Text("取消")))
        }
    }
    private func write() {
        let picker=NSSavePanel()
        picker.allowedContentTypes=[.json];picker.nameFieldStringValue="PCLLF-settings.json"
        guard picker.runModal()==(.OK),let url=picker.url else {return}
        do {
            try SettingsPreview.export(store.settings,to:url)
            NSWorkspace.shared.activateFileViewerSelecting([url])
        } catch {store.failure=Message(text:error.localizedDescription)}
    }
    private func read() {
        let picker=NSOpenPanel()
        picker.allowedContentTypes=[.json]
        guard picker.runModal()==(.OK),let url=picker.url else {return}
        do {
            let data=try SettingsPreview.read(url,current:store.settings)
            if data.names.isEmpty {store.show("文件中的设置与当前相同。")}
            else {review=data}
        } catch {store.failure=Message(text:error.localizedDescription)}
    }
}
