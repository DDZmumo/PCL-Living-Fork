// SPDX-License-Identifier: MPL-2.0
import AppKit
import SwiftUI

struct DownloadableComponent {
    let game,kind,version:String
    var fileName:String {
        switch kind {
        case "optifine":return version
        case "neoforge":return "neoforge-"+version+"-installer.jar"
        default:return "forge-"+game+"-"+version+"-installer.jar"
        }
    }
    var changelog:URL? {
        // Only use known destinations. A remote display string can neither
        // replace the host nor append a new path or query to the action.
        func safe(_ value:String)->Bool {
            !value.isEmpty && value != "." && value != ".." &&
                value.utf8.count <= 180 && value.allSatisfy{$0.isASCII && ($0.isLetter || $0.isNumber || ".-_+".contains($0))}
        }
        guard safe(game),safe(version) else {return nil}
        switch kind {
        case "optifine":
            var link = URLComponents(string:"https://optifine.net/changelog")
            link?.queryItems = [URLQueryItem(name:"f",value:version)]
            return link?.url
        case "forge":
            let release = game+"-"+version
            return URL(string:"https://maven.minecraftforge.net/net/minecraftforge/forge/\(release)/forge-\(release)-changelog.txt")
        case "neoforge":
            return URL(string:"https://maven.neoforged.net/releases/net/neoforged/neoforge/\(version)/neoforge-\(version)-changelog.txt")
        default:return nil
        }
    }
}

struct ComponentDownloadActions:View {
    @EnvironmentObject private var store:WorkbenchStore
    let component:DownloadableComponent
    private var locked:Bool {store.preview || store.exclusiveBusy}
    var body:some View {
        HStack(spacing:2) {
            IconAction(symbol:"square.and.arrow.down",help:"另存为",size:30,action:save)
                .disabled(locked)
            IconAction(symbol:"doc.text",help:"更新日志",size:30,action:openLog)
                .disabled(store.preview || component.changelog == nil)
        }.contextMenu {
            Button("另存为…",action:save).disabled(locked)
            Button("更新日志",action:openLog).disabled(store.preview || component.changelog == nil)
        }
    }
    private func openLog() {
        guard !store.preview,let link = component.changelog else {return}
        NSWorkspace.shared.open(link)
    }
    private func save() {
        guard !locked else {return}
        let dialog = NSSavePanel()
        dialog.title = NativeText.localized("另存为")
        dialog.message = NativeText.localized("仅下载并校验组件文件，不会运行安装器或修改实例。")
        dialog.nameFieldStringValue = component.fileName
        dialog.canCreateDirectories = true
        guard dialog.runModal() == .OK,let url = dialog.url,!locked else {return}
        guard url.pathExtension.lowercased() == "jar",!FileManager.default.fileExists(atPath:url.path) else {
            store.failure = Message(text:"请选择尚未存在的 .jar 文件名。")
            return
        }
        let request:Parameters = ["id":component.game,"component":component.kind,"version":component.version,
            "name":url.lastPathComponent,"root":url.deletingLastPathComponent().resolvingSymlinksInPath().path]
        store.perform("下载 "+component.fileName,kind:.transfer,key:"save:"+url.path) {progress in
            let file:PublishedFile = try await Core.call(.saveComponent,request,report:progress)
            return "已保存 "+file.id
        }
    }
}
