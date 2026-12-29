// SPDX-License-Identifier: MPL-2.0
import SwiftUI
import AppKit
import UniformTypeIdentifiers

struct InstancePackExportView:View {
    @EnvironmentObject private var store:WorkbenchStore
    let item:Instance
    let scope:InstanceRevision
    @State private var inventory:PackExportInventory?
    @State private var error:String?
    @State private var attempt = 0

    var body:some View {
        Group {
            if let inventory {
                PackExportForm(scope:scope,inventory:inventory,reload:{attempt += 1})
                    .id(inventory.signature)
            } else {
                DownloadStatus(message:"正在读取可导出的游戏文件",error:error){attempt += 1}.frosted()
            }
        }.task(id:attempt) {
            inventory = nil
            error = nil
            if store.preview {
                inventory = PackExportInventory(signature:"",name:item.title,version:"1.0",minecraft:item.version,
                    loader:item.loader,optiFine:nil,omitted:0,files:[])
                return
            }
            var input = scope.input
            input["action"] = "scan"
            do {
                let list:PackExportInventory = try await Core.call(.packExport,input)
                guard !Task.isCancelled,scope.current(in:store) else {return}
                inventory = list
            } catch where Task.isCancelled {return}
            catch {self.error = error.localizedDescription}
        }
    }
}

private struct PackExportForm:View {
    @EnvironmentObject private var store:WorkbenchStore
    @Environment(\.workbench) private var style
    let scope:InstanceRevision
    let inventory:PackExportInventory
    let reload:()->Void
    @State private var metadata:PackExportSettings
    @State private var files:Set<Int>
    @State private var hosted = false
    @State private var image:Data?
    @State private var review:PackExportReview?
    @State private var confirmAssets = false
    @State private var confirmPrivacy = false
    @State private var job:UUID?

    init(scope:InstanceRevision,inventory:PackExportInventory,reload:@escaping ()->Void) {
        self.scope = scope
        self.inventory = inventory
        self.reload = reload
        _metadata = State(initialValue:PackExportSettings(title:inventory.name,version:inventory.version,
            format:inventory.optiFine != nil ? .mcbbs:inventory.loader.hasPrefix("LiteLoader") ? .mmc:.modrinth))
        _files = State(initialValue:inventory.defaults)
    }

    private var personal:Bool {inventory.files.contains{files.contains($0.id) && PackExportInventory.personal.contains($0.group)}}
    private func step<Content:View>(_ number:Int,_ title:String,_ description:String,@ViewBuilder content:()->Content)->some View {
        HStack(alignment:.top,spacing:0) {
            Text(String(number)).font(.system(size:14,weight:.semibold)).frame(width:32,height:32)
                .foregroundStyle(number == 1 ? style.paper:style.ink)
                .background(number == 1 ? style.ink:style.paper,in:Circle())
                .overlay(Circle().strokeBorder(style.border)).frame(width:48).padding(.top,2)
            VStack(alignment:.leading,spacing:12) {
                Text(NativeText.localized(title)).font(.system(size:16,weight:.semibold))
                Text(NativeText.localized(description)).font(.callout).opacity(0.8).fixedSize(horizontal:false,vertical:true)
                content()
            }.frame(maxWidth:.infinity,alignment:.leading).padding(18).frosted(radius:14).padding(.bottom,18)
        }.background(alignment:.leading) {
            if number < 3 {Rectangle().fill(style.ink.opacity(0.35)).frame(width:2).padding(.top,34).padding(.leading,23)}
        }
    }
    var body:some View {
        VStack(alignment:.leading,spacing:0) {
            step(1,"整合包信息","Minecraft "+inventory.minecraft+"  ·  "+inventory.loader+"。仅用于本次导出。") {
                description
            }
            step(2,"导出内容",scope.shared ? "当前实例使用共享目录，请核对内容归属。":"展开分类可逐个选择文件。") {
                PackExportFilesView(inventory:inventory,selection:$files)
                HStack {
                    Spacer()
                    Action(title:"重新扫描",symbol:"arrow.clockwise",run:reload)
                }
            }
            step(3,"打包设置","导出的版本和加载器信息会由接收方的启动器解析。") {
                options
            }
        }.disabled(!scope.canWrite(store))
        if let job,let item = store.job(job) {ArchiveProgress(job:item)}
        Color.clear.frame(height:0).preference(key:ResourceDock.self,value:AnyView(
            Action(title:"预览整合包",symbol:"shippingbox",prominent:true,run:preview)
                .disabled(!metadata.valid || !scope.canWrite(store)).padding(4).frosted()
        )).sheet(item:$review) {result in
            confirmation(result)
        }
    }

    private var description:some View {
        HStack(alignment:.top,spacing:14) {
            VStack(spacing:6) {
                Button(action:pickIcon) {
                    VStack {
                        if let image,let picture = NSImage(data:image) {
                            Image(nsImage:picture).resizable().scaledToFit().frame(width:64,height:64)
                        } else {BlockIcon(asset:"Grass",size:64)}
                        Text("选择图片").font(.caption)
                    }.frame(width:102,height:104).background(style.selection,in:RoundedRectangle(cornerRadius:10))
                }.buttonStyle(Feedback())
                if image != nil {Button("移除图标"){image = nil}.buttonStyle(Feedback())}
            }
            VStack(alignment:.leading,spacing:9) {
                TextField("整合包名称",text:$metadata.title).glassInput()
                TextField("版本",text:$metadata.version).glassInput()
                TextField("作者（可选）",text:$metadata.author).glassInput()
                TextField("简介（可选）",text:$metadata.summary).glassInput()
                if !metadata.valid {Text("请填写有效的整合包名称和版本，避免换行或过长的描述。").font(.caption)}
            }
        }
    }
    @ViewBuilder private var options:some View {
        if let opti = inventory.optiFine {
            Text(NativeText.format("已安装 {0}。将使用 MCBBS 格式记录组件版本，不打包 OptiFine 原文件。",opti)).font(.callout)
        } else {
            Setting(title:"整合包格式",note:"."+metadata.format.suffix) {
                GlassChoice(title:"整合包格式",selection:$metadata.format,values:inventory.loader.hasPrefix("LiteLoader") ? [.mmc,.mcbbs]:PackFormat.allCases){$0.title}
            }
        }
        if metadata.format.supportsReferences {
            Toggle("向 "+metadata.format.title+" 查询文件指纹，匹配成功时仅记录下载信息",isOn:$hosted)
                .toggleStyle(WorkbenchCheckBox()).fixedSize(horizontal:false,vertical:true)
            if hosted {
                Text("将向平台提交 Mod、资源包和光影包的文件指纹。未匹配的文件会列出并等待确认。")
                    .font(.caption).opacity(0.82).fixedSize(horizontal:false,vertical:true)
            }
        }
        HStack {
            Action(title:"读取配置",symbol:"folder",run:readSettings)
            Action(title:"保存配置",symbol:"square.and.arrow.down",run:saveSettings)
        }
        Text("导出配置保存名称、版本、格式和整组选中的非个人分类。单项勾选、图片和联网权限不会保存。")
            .font(.caption).opacity(0.76).fixedSize(horizontal:false,vertical:true)
    }

    private var input:Parameters {
        var args = scope.input
        args["signature"] = inventory.signature
        args["title"] = metadata.title
        args["version"] = metadata.version
        args["author"] = metadata.author
        args["summary"] = metadata.summary
        args["format"] = metadata.format.rawValue
        args["files"] = files.sorted()
        args["icon"] = image?.base64EncodedString()
        args["hosted"] = hosted && metadata.format.supportsReferences
        if hosted && metadata.format == .curseforge {args["source"] = "curseforge"}
        return args
    }
    private func preview() {
        guard metadata.valid,scope.canWrite(store) else {return}
        var args = input
        args["action"] = "preview"
        confirmPrivacy = false
        confirmAssets = false
        job = store.perform("检查导出内容") {report in
            let value:PackExportReview = try await Core.call(.packExport,args,report:report)
            try Task.checkCancellation()
            if scope.current(in:store) {review = value}
            return "已完成导出预览"
        }
    }
    private func confirmation(_ result:PackExportReview)->some View {
        VStack(alignment:.leading,spacing:14) {
            Text("导出整合包").font(.title2.bold())
            Text(metadata.title+"  ·  "+metadata.version+"  ·  "+metadata.format.title).lineLimit(2)
            Text(NativeText.format("共 {0} 个文件，{1} 个平台引用。内置文件压缩前约 {2}。",result.count,result.references,
                 ByteCountFormatter.string(fromByteCount:result.bytes,countStyle:.file)))
                .fixedSize(horizontal:false,vertical:true)
            if result.bundled > 0 {
                Text("内置资源（\(result.bundled)）").fontWeight(.medium)
                ScrollView {
                    LazyVStack(alignment:.leading,spacing:6) {
                        ForEach(result.assets,id:\.self) {path in Text(path).textSelection(.enabled)}
                        if result.bundled > result.assets.count {Text("仅列出前 \(result.assets.count) 项。")}
                    }.frame(maxWidth:.infinity,alignment:.leading)
                }.frame(height:min(140,CGFloat(result.assets.count)*24))
                Toggle("仅限个人使用，或已确认拥有内置资源的分发权限",isOn:$confirmAssets)
            }
            Toggle(personal ? "已核对个人数据和配置中的敏感信息":"已检查配置文件中的敏感信息",isOn:$confirmPrivacy)
            HStack {
                Spacer()
                Action(title:"取消"){review = nil}.keyboardShortcut(.cancelAction)
                Action(title:"选择保存位置",prominent:true){export(result)}
                    .disabled(!scope.canWrite(store) || !confirmPrivacy || result.bundled > 0 && !confirmAssets)
            }
        }.toggleStyle(WorkbenchCheckBox()).padding(22).frame(width:510)
    }

    private func export(_ result:PackExportReview) {
        guard scope.canWrite(store),confirmPrivacy,result.bundled == 0 || confirmAssets else {return}
        let panel = NSSavePanel()
        panel.title = NativeText.localized("导出整合包")
        panel.nameFieldStringValue = (metadata.title+"-"+metadata.version)
            .replacingOccurrences(of:"/",with:"-").replacingOccurrences(of:":",with:"-")+"."+metadata.format.suffix
        if let type = UTType(filenameExtension:metadata.format.suffix) {panel.allowedContentTypes = [type]}
        guard panel.runModal() == .OK,let url = panel.url,scope.canWrite(store) else {return}
        review = nil
        var args = input
        do {args["destination"] = try ResourceExport.destination(url.deletingLastPathComponent().resolvingSymlinksInPath())}
        catch {store.failure = Message(text:error.localizedDescription);return}
        args["name"] = url.lastPathComponent
        args["action"] = "export"
        args["proof"] = result.proof
        args["approved"] = true
        args["includeLocal"] = confirmAssets
        job = store.perform("导出整合包 · "+metadata.title) {report in
            let file:PublishedFile = try await Core.call(.packExport,args,report:report)
            NSWorkspace.shared.activateFileViewerSelecting([url])
            return "已导出 "+file.id
        }
    }

    private func pickIcon() {
        let panel = NSOpenPanel()
        panel.title = NativeText.localized("选择本次导出使用的图标")
        panel.allowedContentTypes = [.png,.jpeg,.heic]
        panel.resolvesAliases = false
        guard panel.runModal() == .OK,let file = panel.url else {return}
        do {image = try PackExportSettings.image(file)}
        catch {store.failure = Message(text:error.localizedDescription)}
    }
    private func saveSettings() {
        let panel = NSSavePanel()
        panel.nameFieldStringValue = "整合包导出设置.json"
        panel.allowedContentTypes = [.json]
        guard panel.runModal() == .OK,let url = panel.url else {return}
        var settings = metadata
        settings.groups = Set(Dictionary(grouping:inventory.files,by:\.group)
            .filter{key,rows in !PackExportInventory.personal.contains(key) && rows.allSatisfy{files.contains($0.id)}}.keys)
        do {
            try JSONEncoder().encode(settings).write(to:url,options:.withoutOverwriting)
            store.show("已保存导出配置")
        } catch {store.failure = Message(text:error.localizedDescription)}
    }
    private func readSettings() {
        let panel = NSOpenPanel()
        panel.allowedContentTypes = [.json]
        panel.resolvesAliases = false
        guard panel.runModal() == .OK,let url = panel.url else {return}
        do {
            let info = try url.resourceValues(forKeys:[.isRegularFileKey,.isSymbolicLinkKey,.fileSizeKey])
            guard info.isRegularFile == true,info.isSymbolicLink != true,(info.fileSize ?? Int.max) <= 65536 else {
                throw WorkbenchError("请选择有效的本地导出配置文件。")
            }
            var next = try JSONDecoder().decode(PackExportSettings.self,from:Data(contentsOf:url))
            guard next.valid else {throw WorkbenchError("整合包名称、版本或简介不符合要求。")}
            if inventory.optiFine != nil {next.format = .mcbbs}
            if inventory.loader.hasPrefix("LiteLoader") && next.format.supportsReferences {next.format = .mmc}
            next.groups.subtract(PackExportInventory.personal)
            metadata = next
            files = Set(inventory.files.filter{next.groups.contains($0.group)}.map(\.id))
            hosted = false
        } catch {store.failure = Message(text:error.localizedDescription)}
    }
}
